using System.Net.Mail;
using System.Text.Json;
using Npgsql;

static partial class Catalog
{
    internal static void Map(RouteGroupBuilder r,bool demo)
    {
        r.MapGet("/directory/{type}",async (string type,NpgsqlDataSource db,HttpContext ctx,string? search) =>
        {
            var a=Actor.From(ctx);
            await using var q=await Sql.Open(db);
            string term=(search??"").Trim();
            if(term.Length>100) throw new CrmError(400,"Поиск: до 100 символов.");
            switch(type)
            {
                case "contacts":
                    a.Allow("admin","manager");
                    string phone="";
                    if(term!="") try {phone=Input.Phone(term);} catch(CrmError) {}
                    return await q.Rows("""
                       SELECT c.*,(SELECT count(*) FROM orders o WHERE o.contact_id=c.id) history_count
                       FROM contacts c WHERE $1='' OR c.phone=$2 OR c.extra_phone=$2 OR concat_ws(' ',c.name,c.company,c.phone) ILIKE '%'||$1||'%'
                       ORDER BY c.name LIMIT 100
                       """,term,phone);
                case "technicians":
                    a.Allow("admin","manager");
                    return await q.Rows("SELECT id,name,specialty FROM staff WHERE role='tech' AND active ORDER BY name");
                case "staff":
                    a.Allow("admin");
                    return await q.Rows("SELECT id,login,name,role,specialty,active,stock_access,price_access FROM staff ORDER BY name");
                case "products":
                    return await q.Rows("""
                      SELECT p.id,p.sku,p.name,p.unit,p.retail,CASE WHEN $3 THEN p.purchase END purchase,
                        (SELECT coalesce(sum(qty),0) FROM balances WHERE product_id=p.id AND
                          ($1=0 OR location='main' OR location='tech:'||$1::text)) balance,
                        (SELECT coalesce(sum(qty),0) FROM reserves WHERE product_id=p.id) reserved,
                        (SELECT coalesce(sum(qty),0) FROM balances WHERE product_id=p.id AND location='main')-
                        (SELECT coalesce(sum(qty),0) FROM reserves WHERE product_id=p.id) available
                      FROM products p WHERE concat_ws(' ',p.sku,p.name) ILIKE '%'||$2||'%' ORDER BY p.name LIMIT 100
                      """,a.Role=="tech"?a.Id:0,term,a.Role=="admin" || a.StockAccess);
                case "suppliers":
                    a.Allow("admin","manager");
                    return await q.Rows("SELECT * FROM suppliers WHERE name ILIKE '%'||$1||'%' ORDER BY name LIMIT 100",term);
                case "services":
                    return await q.Rows("SELECT * FROM services WHERE ($1 OR active) AND concat_ws(' ',code,category,name) ILIKE '%'||$2||'%' ORDER BY name LIMIT 100",a.Role!="tech",term);
                case "settings":
                    a.Allow("admin");
                    return await q.Rows("SELECT * FROM settings WHERE key IN ('service_name','service_terms','service_contact') ORDER BY key");
                case "notices":
                    return await q.Rows("SELECT id,order_id,message,created_at,read_at FROM notices WHERE staff_id=$1 ORDER BY id DESC LIMIT 100",a.Id);
                case "needs":
                    return await q.Rows("""
                      SELECT i.*,n.created_at,n.order_id,n.doc_id,o.title,s.name AS supplier,p.sku
                      FROM need_items i JOIN needs n ON n.id=i.need_id JOIN orders o ON o.id=n.order_id
                      LEFT JOIN suppliers s ON s.id=i.supplier_id LEFT JOIN products p ON p.id=i.product_id
                      WHERE ($1=0 OR o.tech_id=$1) ORDER BY i.id DESC LIMIT 100
                      """,a.Role=="tech"?a.Id:0);
                case "documents":
                    return await q.Rows("""
                      SELECT d.id,d.order_id,d.kind,d.state,d.revision,d.created_at,c.name client FROM documents d JOIN orders o ON o.id=d.order_id
                      JOIN contacts c ON c.id=o.contact_id WHERE ($1=0 OR o.tech_id=$1)
                      AND concat_ws(' ',o.id,d.id,c.name,d.kind) ILIKE '%'||$2||'%' ORDER BY d.id DESC LIMIT 100
                      """,a.Role=="tech"?a.Id:0,term);
                case "calendar":
                    return await q.Rows("""
                      SELECT order_id,title,event,stamp FROM (
                        SELECT o.id AS order_id,o.title,e.event,e.stamp FROM orders o CROSS JOIN LATERAL
                          (VALUES('visit',o.visit_at),('diagnosis',o.diagnosis_due),('deadline',o.deadline)) AS e(event,stamp)
                          WHERE ($1=0 OR o.tech_id=$1) AND o.state NOT IN ('closed','cancelled')
                        UNION ALL
                        SELECT o.id,o.title,'arrival',i.expected_at FROM need_items i JOIN needs n ON n.id=i.need_id JOIN orders o ON o.id=n.order_id
                          WHERE ($1=0 OR o.tech_id=$1) AND i.received<i.qty AND o.state NOT IN ('closed','cancelled')
                      ) entries WHERE stamp IS NOT NULL AND stamp>=now()-interval '31 days' ORDER BY stamp LIMIT 250
                      """,a.Role=="tech"?a.Id:0);
                case "outbox":
                    a.Allow("admin","manager");
                    return await q.Rows("""
                       SELECT b.id,b.order_id,b.channel,b.status,b.attempts,b.next_attempt,b.provider_id FROM outbox b
                       JOIN orders o ON o.id=b.order_id WHERE $1=0 OR o.manager_id=$1 ORDER BY b.next_attempt DESC LIMIT 100
                       """,a.Role=="admin"?0:a.Id);
                case "history":
                    a.Allow("admin");
                    return await q.Rows("SELECT a.id,a.order_id,a.action,a.details::text,a.created_at,s.name FROM audit a JOIN staff s ON s.id=a.staff_id ORDER BY id DESC LIMIT 250");
                default: throw new CrmError(404,"Раздел не найден.");
            }
        });
        r.MapGet("/contacts/{id:int}/orders",async (int id,NpgsqlDataSource db,HttpContext ctx) =>
        {
            Actor.From(ctx).Allow("admin","manager");
            await using var q=await Sql.Open(db);
            return await q.Rows("SELECT id,title,state,created_at FROM orders WHERE contact_id=$1 ORDER BY id DESC LIMIT 100",id);
        });
        r.MapPost("/directory/{type}",(string type,JsonElement b,NpgsqlDataSource db,HttpContext ctx)=>
            Orders.Mutation(db,ctx,"directory/"+type,b,(q,a)=>Save(q,a,type,b,demo)));
        r.MapPost("/services/import-csv", async (HttpRequest req, NpgsqlDataSource db, HttpContext ctx) =>
        {
            Actor.From(ctx).Prices();
            if (!req.HasFormContentType) throw new CrmError(400, "Ожидается файл CSV.");
            var form = await req.ReadFormAsync();
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length == 0) throw new CrmError(400, "Выберите непустой CSV-файл.");
            if (file.Length > 2 * 1024 * 1024) throw new CrmError(400, "Файл слишком большой (максимум 2 МБ).");
            using var reader = new StreamReader(file.OpenReadStream(), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string text = await reader.ReadToEndAsync();
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2) throw new CrmError(400, "В файле нет строк для импорта.");
            char sep = lines[0].Contains(';') ? ';' : ',';
            var headers = lines[0].Split(sep).Select(h => h.Trim().Trim('\uFEFF', '"').ToLowerInvariant()).ToArray();
            int iCat = Array.IndexOf(headers, "category");
            int iName = Array.IndexOf(headers, "name");
            int iPrice = Array.IndexOf(headers, "price");
            int iCode = Array.IndexOf(headers, "code");
            int iUnit = Array.IndexOf(headers, "unit");
            if (iName < 0 || iPrice < 0) throw new CrmError(400, "В заголовке CSV должны быть колонки name и price.");
            await using var q = await Sql.Open(db);
            int imported = 0, skipped = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                var cols = lines[i].Split(sep).Select(c => c.Trim().Trim('"')).ToArray();
                if (cols.Length <= Math.Max(iName, iPrice)) { skipped++; continue; }
                string name = cols[iName];
                if (string.IsNullOrWhiteSpace(name) || !decimal.TryParse(cols[iPrice].Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal price) || price < 0)
                { skipped++; continue; }
                string cat = iCat >= 0 && iCat < cols.Length && !string.IsNullOrWhiteSpace(cols[iCat]) ? cols[iCat] : "Общее";
                string unit = iUnit >= 0 && iUnit < cols.Length && !string.IsNullOrWhiteSpace(cols[iUnit]) ? cols[iUnit] : "усл.";
                string code = iCode >= 0 && iCode < cols.Length && !string.IsNullOrWhiteSpace(cols[iCode])
                    ? cols[iCode]
                    : "CSV-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{cat}|{name}"))).Substring(0, 8);
                await q.Run("""
                    INSERT INTO services(code, name, category, unit, price, active)
                    VALUES($1, $2, $3, $4, $5, true)
                    ON CONFLICT (code) DO UPDATE SET name=EXCLUDED.name, category=EXCLUDED.category, unit=EXCLUDED.unit, price=EXCLUDED.price, active=true
                    """, code, name, cat, unit, price);
                imported++;
            }
            return new { imported, skipped };
        });
        r.MapPost("/notices/read",async (NpgsqlDataSource db,HttpContext ctx)=>
        {
            await using var q=await Sql.Open(db);
            await q.Run("UPDATE notices SET read_at=now() WHERE staff_id=$1 AND read_at IS NULL",Actor.From(ctx).Id);
            return Results.NoContent();
        });
        r.MapGet("/drafts/{key}",async (string key,NpgsqlDataSource db,HttpContext ctx)=>
        {
            DraftKey(key);
            await using var q=await Sql.Open(db);
            var data=await q.Value<string>("SELECT data::text FROM drafts WHERE staff_id=$1 AND key=$2",Actor.From(ctx).Id,key);
            return data is null?Results.NoContent():Results.Text(data,"application/json");
        });
        r.MapPut("/drafts/{key}",async (string key,JsonElement data,NpgsqlDataSource db,HttpContext ctx)=>
        {
            DraftKey(key);
            string raw=data.GetRawText();
            if(raw.Length>20000) throw new CrmError(413,"Черновик слишком большой.");
            await using var q=await Sql.Open(db);
            await q.Run("""
                INSERT INTO drafts(staff_id,key,data) VALUES($1,$2,$3::jsonb) ON CONFLICT(staff_id,key)
                DO UPDATE SET data=excluded.data,updated_at=now()
                """,Actor.From(ctx).Id,key,raw);
            return Results.NoContent();
        });
        r.MapDelete("/drafts/{key}",async (string key,NpgsqlDataSource db,HttpContext ctx)=>
        {
            DraftKey(key);
            await using var q=await Sql.Open(db);
            await q.Run("DELETE FROM drafts WHERE staff_id=$1 AND key=$2",Actor.From(ctx).Id,key);
            return Results.NoContent();
        });
        r.MapPost("/password",async (JsonElement b,NpgsqlDataSource db,HttpContext ctx)=>
        {
            var a=Actor.From(ctx);
            var current=Input.Text(b,"current",256,true,false);
            var next=NewPassword(b);
            await using var q=await Sql.Open(db);
            await q.Begin();
            var hash=await q.Value<string>("SELECT password FROM staff WHERE id=$1 FOR UPDATE",a.Id);
            if(Security.Hasher.VerifyHashedPassword(a.Login,hash,current)==Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed)
                throw new CrmError(400,"Текущий пароль неверен.");
            await q.Run("UPDATE staff SET password=$2 WHERE id=$1",a.Id,Security.Hasher.HashPassword(a.Login,next));
            await q.Run("DELETE FROM sessions WHERE staff_id=$1",a.Id);
            await Orders.Log(q,a,null,"password-change");
            await q.Commit();
            return Results.NoContent();
        });
        Reports.Map(r);
        Import.Map(r);
    }
    private static void DraftKey(string key)
    {
        if(key.Length>48 || key.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-')) throw new CrmError(400,"Неверный ключ черновика.");
    }
    private static string NewPassword(JsonElement b)
    {
        var pass=Input.Text(b,"password",256,true,false);
        if(pass.Length<14) throw new CrmError(400,"Пароль должен содержать не менее 14 символов.");
        return pass;
    }
    private static async Task<object> Save(Sql q,Actor a,string type,JsonElement b,bool demo)
    {
        a.Allow("admin","manager");
        int? id=Input.Id(b,"id");
        switch(type)
        {
            case "contacts":
                var name=Input.Text(b,"name",160,true);
                if(name.Split(' ',StringSplitOptions.RemoveEmptyEntries).Length<2) throw new CrmError(400,"Укажите фамилию и имя.");
                var phone=Input.Phone(Input.Text(b,"phone",30,true));
                if(await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM contacts WHERE (phone=$1 OR extra_phone=$1) AND id<>coalesce($2::int,0))",phone,id))
                    Input.Text(b,"duplicate_reason",500,true);
                var extra=Input.Text(b,"extra_phone",30);
                if(extra!="") extra=Input.Phone(extra);
                var email=Email(b);
                var address=Input.Text(b,"address",300);
                var company=Input.Text(b,"company",200);
                var inn=Input.Text(b,"inn",12);
                if(inn!="" && (inn.Length is not(10 or 12) || inn.Any(c=>!char.IsAsciiDigit(c)))) throw new CrmError(400,"Проверьте ИНН.");
                var discount=Input.Field(b,"discount").ValueKind==JsonValueKind.Undefined?0:Input.Number(b,"discount",0,100);
                var note=Input.Text(b,"note",1000);
                id=id is null?
                    await q.Value<int>("INSERT INTO contacts(name,phone,extra_phone,email,address,company,inn,discount,note) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) RETURNING id",name,phone,extra,email,address,company,inn,discount,note):
                    await q.Value<int>("UPDATE contacts SET name=$1,phone=$2,extra_phone=$3,email=$4,address=$5,company=$6,inn=$7,discount=$8,note=$9 WHERE id=$10 RETURNING id",name,phone,extra,email,address,company,inn,discount,note,id);
                break;
            case "staff":
                a.Allow("admin");
                if(id is null)
                {
                    var login=Input.Text(b,"login",80,true).ToLowerInvariant();
                    if(login.Any(c=>!(char.IsAsciiLetterOrDigit(c) || "._-".Contains(c)))) throw new CrmError(400,"Неверный формат логина.");
                    id=await q.Value<int>("INSERT INTO staff(login,name,password,role,specialty,stock_access,price_access) VALUES($1,$2,$3,$4,$5,$6,$7) RETURNING id",
                        login,Input.Text(b,"name",160,true),Security.Hasher.HashPassword(login,NewPassword(b)),Input.Choice(b,"role","admin","manager","tech"),Input.Text(b,"specialty",80),Input.Flag(b,"stock_access"),Input.Flag(b,"price_access"));
                }
                else
                {
                    if(id==a.Id) throw new CrmError(409,"Нельзя менять свою роль или блокировать свой аккаунт.");
                    var role=Input.Choice(b,"role","admin","manager","tech");
                    var active=Input.Flag(b,"active");
                    if((!active || role!="tech") && await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM orders WHERE tech_id=$1 AND state NOT IN ('closed','cancelled'))",id))
                        throw new CrmError(409,"Переназначьте открытые заказы мастера.");
                    id=await q.Value<int>("UPDATE staff SET role=$2,active=$3,specialty=$4,stock_access=$5,price_access=$6 WHERE id=$1 RETURNING id",id,role,active,Input.Text(b,"specialty",80),Input.Flag(b,"stock_access"),Input.Flag(b,"price_access"));
                    if(Input.Field(b,"password").ValueKind==JsonValueKind.String && Input.Text(b,"password",256)!="")
                    {
                        var login=await q.Value<string>("SELECT login FROM staff WHERE id=$1",id);
                        if(login is not null) await q.Run("UPDATE staff SET password=$2 WHERE id=$1",id,Security.Hasher.HashPassword(login,NewPassword(b)));
                    }
                    await q.Run("DELETE FROM sessions WHERE staff_id=$1",id);
                }
                break;
            case "products":
                a.Stock();
                var sku=Input.Text(b,"sku",70,true);
                var product=Input.Text(b,"name",160,true);
                var unit=Unit(b);
                var retail=Input.Number(b,"retail");
                var purchase=Input.Number(b,"purchase");
                id=id is null?await q.Value<int>("INSERT INTO products(sku,name,unit,retail,purchase) VALUES($1,$2,$3,$4,$5) RETURNING id",sku,product,unit,retail,purchase):
                    await q.Value<int>("UPDATE products SET sku=$1,name=$2,retail=$4,purchase=$5 WHERE id=$6 AND unit=$3 RETURNING id",sku,product,unit,retail,purchase,id);
                break;
            case "stock-in":
                a.Stock();
                int pid=Input.Id(b,"product_id",true)!.Value;
                var item=await Inventory.Product(q,pid,true);
                var qty=Inventory.Quantity(b,item.Get<string>("unit"));
                var reason=Input.Text(b,"reason",500,true);
                await Inventory.Balance(q,pid,"main",qty);
                id=await Inventory.Record(q,a,pid,null,"arrival",qty,"main",item.Get<decimal>("retail"),reason);
                break;
            case "suppliers":
                id=id is null?await q.Value<int>("INSERT INTO suppliers(name,phone,email,note) VALUES($1,$2,$3,$4) RETURNING id",Input.Text(b,"name",160,true),Input.Text(b,"phone",30),Email(b),Input.Text(b,"note",1000)):
                    await q.Value<int>("UPDATE suppliers SET name=$1,phone=$2,email=$3,note=$4 WHERE id=$5 RETURNING id",Input.Text(b,"name",160,true),Input.Text(b,"phone",30),Email(b),Input.Text(b,"note",1000),id);
                break;
            case "services":
                a.Prices();
                var code=Input.Text(b,"code",70,true);
                var service=Input.Text(b,"name",160,true);
                var cat=Input.Text(b,"category",80,true);
                var measure=Unit(b);
                var price=Input.Number(b,"price");
                bool activeService=Input.Field(b,"active").ValueKind!=JsonValueKind.False;
                var previous=id.HasValue?await q.One("SELECT name,price,active FROM services WHERE id=$1 FOR UPDATE",id):null;
                id=id is null?await q.Value<int>("INSERT INTO services(code,name,category,unit,price,active) VALUES($1,$2,$3,$4,$5,$6) RETURNING id",code,service,cat,measure,price,activeService):
                    await q.Value<int>("UPDATE services SET code=$1,name=$2,category=$3,unit=$4,price=$5,active=$6 WHERE id=$7 RETURNING id",code,service,cat,measure,price,activeService,id);
                await Orders.Log(q,a,null,"service-price",new {id,previous,price,activeService});
                break;
            case "settings":
                a.Allow("admin");
                var key=Input.Choice(b,"key","service_name","service_terms","service_contact");
                await q.Run("INSERT INTO settings VALUES($1,$2) ON CONFLICT(key) DO UPDATE SET value=excluded.value",key,Input.Text(b,"value",3000,true));
                await Orders.Log(q,a,null,"settings",new {key});
                return new {key};
            case "outbox-attempt":
                if(!demo) throw new CrmError(403,"Ручная симуляция доступна только в учебном режиме.");
                var message=Input.GuidField(b,"message_id");
                var result=await q.One("""
                    UPDATE outbox b SET attempts=attempts+1,status='error',next_attempt=now()+interval '5 minutes'
                    FROM orders o WHERE o.id=b.order_id AND b.id=$1 AND ($2=0 OR o.manager_id=$2)
                    AND b.status IN ('queued','error') AND b.attempts<3 AND b.next_attempt<=now() RETURNING b.attempts,b.status
                    """,message,a.Role=="admin"?0:a.Id) ?? throw new CrmError(409,"Повтор пока недоступен.");
                return result;
            default: throw new CrmError(404,"Раздел не найден.");
        }
        if(id is null or 0) throw new CrmError(404,"Запись отсутствует или изменение недопустимо.");
        await Orders.Log(q,a,null,"directory-"+type,new {id});
        return new {id};
    }
    private static string Unit(JsonElement b) => Input.Choice(b,"unit","шт","м","л","г","кг","час");
    private static string Email(JsonElement b)
    {
        var email=Input.Text(b,"email",254);
        if(email!="" && (!MailAddress.TryCreate(email,out var parsed) || parsed.Address!=email)) throw new CrmError(400,"Проверьте email.");
        return email;
    }
}
