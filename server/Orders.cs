using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

static partial class Orders
{
    internal const string Summary = """
        SELECT o.*,c.name AS client,c.phone,c.email,c.company,c.discount,m.name AS manager,t.name AS technician
        FROM orders o JOIN contacts c ON c.id=o.contact_id
        JOIN staff m ON m.id=o.manager_id LEFT JOIN staff t ON t.id=o.tech_id
        """;
    internal static async Task<Row> Access(Sql q, Actor user, int id, bool locked=false)
    {
        var order = await q.One(Summary + " WHERE o.id=$1" + (locked ? " FOR UPDATE OF o" : ""),id);
        if (order is null || user.Role=="tech" && order.Get<int>("tech_id")!=user.Id)
            throw new CrmError(404,"Заказ недоступен.");
        order.Remove("public_hash");
        return order;
    }
    internal static Task Log(Sql q, Actor user, int? id, string action, object? details=null) =>
        q.Run("INSERT INTO audit(order_id,staff_id,action,details) VALUES($1,$2,$3,$4::jsonb)",id,user.Id,action,JsonSerializer.Serialize(details??new {}));
    internal static Task Notify(Sql q, int id, int userId, string text) =>
        q.Run("INSERT INTO notices(order_id,staff_id,message) VALUES($1,$2,$3)",id,userId,text);
    internal static async Task<object> Mutation(NpgsqlDataSource db, HttpContext ctx, string route, JsonElement body, Func<Sql,Actor,Task<object>> action)
    {
        var user=Actor.From(ctx);
        if(!Guid.TryParse(ctx.Request.Headers["Idempotency-Key"].ToString(),out var key))
            throw new CrmError(400,"Укажите ключ операции UUID.");
        var fingerprint=Security.Hash(route+"\n"+body.GetRawText());
        await using var q=await Sql.Open(db);
        await q.Begin();
        await q.Run("SELECT pg_advisory_xact_lock($1,hashtext($2))",user.Id,key.ToString());
        var previous=await q.One("SELECT fingerprint,response::text FROM request_keys WHERE staff_id=$1 AND key=$2",user.Id,key);
        if(previous is not null)
        {
            if(previous.Get<string>("fingerprint")!=fingerprint) throw new CrmError(409,"Этот ключ уже использован для других данных.");
            if(user.Role=="tech" && route.StartsWith("order/") && int.TryParse(route.Split('/')[1],out var id))
                await Access(q,user,id,true);
            return JsonSerializer.Deserialize<JsonElement>(previous.Get<string>("response"));
        }
        var result=await action(q,user);
        if(!route.EndsWith("/public-link"))
            await q.Run("INSERT INTO request_keys VALUES($1,$2,$3,$4::jsonb)",user.Id,key,fingerprint,JsonSerializer.Serialize(result));
        await q.Commit();
        return result;
    }

    public static void Map(RouteGroupBuilder r)
    {
        r.MapGet("/orders", async (NpgsqlDataSource db,HttpContext ctx,string? search,string? filter,int? page) =>
        {
            var a=Actor.From(ctx);
            int p=Math.Clamp(page??1,1,100000);
            string term=(search??"").Trim();
            if(term.Length>100) throw new CrmError(400,"Поиск: до 100 символов.");
            string phone="";
            if(term.Length>0) try { phone=Input.Phone(term); } catch(CrmError) { }
            var query="""
             WHERE ($1=0 OR o.tech_id=$1) AND ($2='' OR concat_ws(' ',o.id,c.name,c.phone,c.company,o.address,o.model,o.serial,o.title) ILIKE '%'||$2||'%' OR c.phone=$3)
             AND ($4='' OR o.state=$4 OR o.kind=$4 OR
                  ($4='active' AND o.state NOT IN ('closed','cancelled')) OR
                  ($4='unassigned' AND o.tech_id IS NULL AND o.state='new') OR
                  ($4='overdue' AND o.deadline<now() AND o.state NOT IN ('closed','cancelled')) OR
                  ($4='diagnosis_overdue' AND o.diagnosis_due<now() AND o.diagnosis='' AND o.state NOT IN ('closed','cancelled')))
             """;
            await using var q=await Sql.Open(db);
            int tech=a.Role=="tech"?a.Id:0;
            var rows=await q.Rows(Summary+" "+query+" ORDER BY o.id DESC LIMIT 20 OFFSET $5",tech,term,phone,filter??"",(p-1)*20);
            rows.ForEach(row=>row.Remove("public_hash"));
            long count=await q.Value<long>("SELECT count(*) FROM orders o JOIN contacts c ON c.id=o.contact_id "+query,tech,term,phone,filter??"");
            return new { rows,count,page=p };
        });
        r.MapGet("/overview",async (NpgsqlDataSource db,HttpContext ctx) =>
        {
            await using var q=await Sql.Open(db);
            var a=Actor.From(ctx);
            return await q.One("""
                SELECT count(*) FILTER(WHERE state NOT IN ('closed','cancelled')) active,
                count(*) FILTER(WHERE state='parts') parts,
                count(*) FILTER(WHERE state='review') review,
                count(*) FILTER(WHERE state='closed') closed,
                count(*) FILTER(WHERE tech_id IS NULL AND state='new') unassigned,
                count(*) FILTER(WHERE deadline<now() AND state NOT IN ('closed','cancelled')) overdue,
                count(*) FILTER(WHERE diagnosis_due<now() AND diagnosis='' AND state NOT IN ('closed','cancelled')) diagnosis_overdue
                FROM orders WHERE $1=0 OR tech_id=$1
                """,a.Role=="tech"?a.Id:0);
        });
        r.MapGet("/orders/{id:int}",async (int id,NpgsqlDataSource db,HttpContext ctx) =>
        {
            var a=Actor.From(ctx);
            await using var q=await Sql.Open(db);
            var order=await Access(q,a,id);
            return new {
                order,
                files=await q.Rows("SELECT id,name,kind,mime,created_at FROM files WHERE order_id=$1 ORDER BY created_at",id),
                documents=await q.Rows("""
                    SELECT d.id,d.kind,d.state,d.revision,d.signed_file,d.generated_at,d.reason,
                    (SELECT coalesce(sum(round(qty*price,2)),0) FROM doc_lines WHERE doc_id=d.id) total,
                    (SELECT coalesce(jsonb_agg(to_jsonb(l) ORDER BY l.id),'[]')::text FROM doc_lines l WHERE l.doc_id=d.id) lines
                    FROM documents d WHERE d.order_id=$1 ORDER BY d.id DESC
                    """,id),
                needs=await q.Rows("SELECT i.*,n.created_at,n.order_id,n.doc_id FROM need_items i JOIN needs n ON n.id=i.need_id WHERE n.order_id=$1 ORDER BY i.id",id),
                stock=await q.Rows("SELECT s.id,s.kind,s.qty,s.location,s.retail,p.name,s.created_at FROM stock s JOIN products p ON p.id=s.product_id WHERE s.order_id=$1 ORDER BY s.id DESC",id),
                reserves=await q.Rows("SELECT r.*,p.name FROM reserves r JOIN products p ON p.id=r.product_id WHERE order_id=$1 AND qty>0",id),
                payments=await q.Rows("SELECT id,amount,method,reason,created_at FROM payments WHERE order_id=$1 ORDER BY id DESC",id),
                calls=await q.Rows("SELECT id,author_id,outcome,note,retry_at,created_at FROM calls WHERE order_id=$1 ORDER BY id DESC",id),
                reviews=await q.Rows("SELECT * FROM reviews WHERE order_id=$1 ORDER BY id DESC",id),
                transfers=await q.Rows("SELECT * FROM transfers WHERE order_id=$1 ORDER BY id DESC",id),
                audit=await q.Rows("SELECT a.id,a.action,a.details::text,a.created_at,s.name FROM audit a JOIN staff s ON s.id=a.staff_id WHERE a.order_id=$1 ORDER BY a.id DESC LIMIT 200",id)
            };
        });
        r.MapPost("/orders",(JsonElement body,NpgsqlDataSource db,HttpContext ctx) =>
            Mutation(db,ctx,"create",body,(q,a)=>Create(q,a,body)));
        r.MapPost("/orders/{id:int}/actions/{act}",(int id,string act,JsonElement body,NpgsqlDataSource db,HttpContext ctx) =>
            Mutation(db,ctx,$"order/{id}/{act}",body,(q,a)=>Apply(q,a,id,act,body)));
        r.MapGet("/orders/{id:int}/label",async (int id,NpgsqlDataSource db,HttpContext ctx) =>
        {
            await using var q=await Sql.Open(db);
            var order=await Access(q,Actor.From(ctx),id);
            return Results.File(Printouts.Label(order),"application/pdf",$"label-{id}.pdf");
        });
        r.MapGet("/orders/{id:int}/documents/{doc:int}/pdf",async (int id,int doc,NpgsqlDataSource db,HttpContext ctx) =>
        {
            await using var q=await Sql.Open(db);
            await Access(q,Actor.From(ctx),id);
            var bytes=await q.Value<byte[]>("SELECT pdf FROM documents WHERE id=$1 AND order_id=$2",doc,id);
            return bytes is null ? Results.NotFound() : Results.File(bytes,"application/pdf",$"document-{doc}.pdf");
        });
        r.MapGet("/orders/{id:int}/files/{file:guid}",async (int id,Guid file,NpgsqlDataSource db,HttpContext ctx) =>
        {
            await using var q=await Sql.Open(db);
            await Access(q,Actor.From(ctx),id);
            var record=await q.One("SELECT contents,mime,name FROM files WHERE id=$1 AND order_id=$2",file,id)
                ?? throw new CrmError(404,"Файл недоступен.");
            return Results.File(record.Get<byte[]>("contents"),record.Get<string>("mime"),record.Get<string>("name"));
        });
        r.MapPost("/orders/{id:int}/files",Upload);
    }

    private static async Task<object> Create(Sql q,Actor a,JsonElement b)
    {
        a.Allow("admin","manager");
        var contact=Input.Id(b,"contact_id",true);
        var client=await q.One("SELECT * FROM contacts WHERE id=$1",contact) ?? throw new CrmError(400,"Клиент не найден.");
        var kind=Input.Choice(b,"kind","visit","workshop");
        var type=Input.Choice(b,"work_type","maintenance","repair","installation","repeat","warranty");
        var category=Input.Text(b,"category",80,true);
        var prior=Input.Id(b,"previous_id",type is "repeat" or "warranty");
        if(prior.HasValue && !await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM orders WHERE id=$1 AND contact_id=$2)",prior,contact))
            throw new CrmError(400,"Предыдущий заказ должен относиться к этому клиенту.");
        var deadline=Input.Date(b,"deadline");
        string address=Input.Text(b,"address",300);
        if(address=="") address=client.Get<string>("address");
        if(kind=="visit" && address=="") throw new CrmError(400,"Укажите адрес выезда.");
        string location=Input.Text(b,"location",100,kind=="workshop");
        string condition=Input.Text(b,"condition",1000,kind=="workshop");
        string kit=Input.Text(b,"kit",400,kind=="workshop");
        string serial=Input.Text(b,"serial",100);
        string serialReason=Input.Text(b,"serial_reason",300,kind=="workshop"&&serial=="");
        var diagnosisDue=Input.Date(b,"diagnosis_due",kind=="workshop");
        if(kind=="workshop" && !Input.Flag(b,"inspected")) throw new CrmError(400,"Подтвердите осмотр и комплектность.");
        var received=Input.Date(b,"received_at");
        var receivedReason=Input.Text(b,"received_reason",300,received.HasValue);
        int? technician=Input.Id(b,"tech_id");
        bool auto=Input.Flag(b,"auto");
        if(auto)
        {
            await q.Run("SELECT pg_advisory_xact_lock(0,42)");
            technician=await PickTech(q,category);
        }
        if(technician.HasValue) await ValidateTech(q,a,technician.Value,category,deadline,Input.Text(b,"assign_reason",300));
        var orderId=await q.Value<int>("UPDATE order_counter SET next_number=next_number+1 RETURNING next_number-1");
        await q.Run("""
          INSERT INTO orders(id,contact_id,manager_id,tech_id,kind,work_type,title,channel,received_at,assigned_at,deadline,diagnosis_due,visit_at,
          address,category,brand,model,serial,problem,priority,location,condition,kit,previous_id)
          VALUES($1,$2,$3,$4,$5,$6,$7,$8,coalesce($9,now()),CASE WHEN $4::int IS NULL THEN NULL ELSE now() END,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23)
          """,orderId,contact,a.Id,technician,kind,type,Input.Text(b,"title",120,true),Input.Choice(b,"channel","phone","walkin","web","messenger","other"),received,
          deadline,diagnosisDue,Input.Date(b,"visit_at"),address,category,Input.Text(b,"brand",100),Input.Text(b,"model",100),serial,Input.Text(b,"problem",2000,true),
          Input.Choice(b,"priority","low","normal","high","urgent"),location,condition,kit,prior);
        await Log(q,a,orderId,"create",new {serialReason,receivedReason,auto,technician});
        if(kind=="workshop") await Documents.Draft(q,a,orderId,"receipt","");
        if(technician.HasValue) await Notify(q,orderId,technician.Value,"Вам назначен заказ");
        else if(auto) await Notify(q,orderId,a.Id,"Нет мастера нужной специализации");
        var clientChannel=Input.Text(b,"client_channel",20);
        if(clientChannel=="") clientChannel=Input.Flag(b,"notify_email")?"email":"none";
        if(clientChannel is not ("none" or "email" or "sms" or "messenger"))
            throw new CrmError(400,"Недопустимый канал уведомлений.");
        if(clientChannel!="none")
        {
            string recipient=client.Get<string>(clientChannel=="email"?"email":"phone");
            if(recipient=="") throw new CrmError(400,"У клиента нет email для отправки.");
            await q.Run("INSERT INTO outbox(id,order_id,channel,recipient,message) VALUES($1,$2,$3,$4,$5)",Guid.NewGuid(),orderId,clientChannel,recipient,$"Ваш заказ №{orderId} принят.");
        }
        return new { id=orderId,version=1,tech_id=technician };
    }
    private static async Task<int?> PickTech(Sql q,string category) =>
        (await q.One("""
            SELECT s.id FROM staff s WHERE active AND role='tech' AND lower(s.specialty)=lower($1)
            ORDER BY (SELECT count(*) FROM orders WHERE tech_id=s.id AND state NOT IN ('closed','cancelled')),s.id LIMIT 1
            """,category))?.Get<int>("id");
    private static async Task ValidateTech(Sql q,Actor a,int id,string category,DateTime? deadline,string reason)
    {
        var t=await q.One("SELECT specialty FROM staff WHERE id=$1 AND role='tech' AND active",id)
            ?? throw new CrmError(400,"Активный мастер не найден.");
        if(deadline is null) throw new CrmError(400,"Перед назначением укажите крайний срок.");
        if(!string.Equals(t.Get<string>("specialty"),category,StringComparison.OrdinalIgnoreCase) && (a.Role!="admin" || reason==""))
            throw new CrmError(409,"Другая специализация требует решения руководителя и причины.");
    }

    private static async Task<IResult> Upload(int id,NpgsqlDataSource db,HttpContext ctx)
    {
        var a=Actor.From(ctx);
        string name;
        try { name=Path.GetFileName(Uri.UnescapeDataString(ctx.Request.Headers["X-File-Name"].ToString())); }
        catch(ArgumentException) { throw new CrmError(400,"Некорректное имя файла."); }
        var kind=ctx.Request.Query["kind"].ToString();
        if(kind is not ("intake" or "diagnosis" or "signed" or "issue" or "payment"))
            throw new CrmError(400,"Укажите тип файла.");
        if(name.Length is 0 or > 180 || name.Any(char.IsControl)) throw new CrmError(400,"Некорректное имя файла.");
        await using(var open=await Sql.Open(db)) await Access(open,a,id);
        int max=25*1024*1024;
        if(ctx.Request.ContentLength is > 26214400 or 0) throw new CrmError(413,"Допустим файл размером до 25 МБ.");
        using var buffer=new MemoryStream();
        var chunk=new byte[65536];
        int n;
        while((n=await ctx.Request.Body.ReadAsync(chunk,ctx.RequestAborted))>0)
        {
            if(buffer.Length+n>max) throw new CrmError(413,"Файл слишком большой.");
            buffer.Write(chunk,0,n);
        }
        var bytes=buffer.ToArray();
        var ext=Path.GetExtension(name).ToLowerInvariant();
        string mime=ext switch
        {
            ".jpg" or ".jpeg" when bytes.AsSpan().StartsWith(new byte[]{255,216,255}) && bytes.AsSpan().EndsWith(new byte[]{255,217}) => "image/jpeg",
            ".png" when bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}) && bytes.AsSpan().EndsWith(new byte[]{73,69,78,68,174,66,96,130}) => "image/png",
            ".pdf" when bytes.AsSpan().StartsWith("%PDF-"u8) && System.Text.Encoding.ASCII.GetString(bytes[^Math.Min(bytes.Length,50)..]).TrimEnd().EndsWith("%%EOF") => "application/pdf",
            _ => throw new CrmError(400,"Загрузите целый PNG, JPEG или PDF соответствующего расширения.")
        };
        if(mime=="application/pdf" && kind is "intake" or "diagnosis") throw new CrmError(400,"Для осмотра приложите фотографию.");
        if(mime.StartsWith("image/") && bytes.Length>15*1024*1024) throw new CrmError(413,"Фотография должна быть до 15 МБ.");
        string hash=Convert.ToHexString(SHA256.HashData(bytes));
        await using var q=await Sql.Open(db);
        await q.Begin();
        await Access(q,a,id,true);
        var existing=await q.One("SELECT id FROM files WHERE order_id=$1 AND kind=$2 AND sha256=$3",id,kind,hash);
        if(existing is not null) return Results.Ok(new {id=existing.Get<Guid>("id")});
        if(mime.StartsWith("image/") && await q.Value<long>("SELECT count(*) FROM files WHERE order_id=$1 AND kind=$2 AND mime LIKE 'image/%'",id,kind)>=10)
            throw new CrmError(409,"К этапу можно приложить до 10 фотографий.");
        var file=Guid.NewGuid();
        await q.Run("INSERT INTO files(id,order_id,author_id,kind,name,mime,sha256,contents) VALUES($1,$2,$3,$4,$5,$6,$7,$8)",file,id,a.Id,kind,name,mime,hash,bytes);
        await Log(q,a,id,"upload",new {file,kind,name});
        await q.Commit();
        return Results.Ok(new {id=file});
    }

    internal static Task<decimal> Paid(Sql q,int id) => q.Value<decimal>("SELECT coalesce(sum(amount),0) FROM payments WHERE order_id=$1",id);
    private static Task Change(Sql q,int id,string state) => q.Run("UPDATE orders SET state=$2 WHERE id=$1",id,state);
    private static void Assigned(Actor a,int tech)
    {
        if(tech!=a.Id || a.Role!="tech") throw new CrmError(403,"Действие выполняет назначенный мастер.");
    }
    internal static void Require(string state,params string[] allowed)
    {
        if(!allowed.Contains(state)) throw new CrmError(409,"Действие недоступно на текущем этапе.");
    }
    private static void Workshop(Row order)
    {
        if(order.Get<string>("kind")!="workshop" || order["issued_at"] is not null)
            throw new CrmError(409,"Техника не находится на хранении.");
    }
}
