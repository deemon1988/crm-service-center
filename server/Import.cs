using System.Text.Json;
using Npgsql;

static class Import
{
    internal static void Map(RouteGroupBuilder r)
    {
        r.MapPost("/import",(JsonElement b,NpgsqlDataSource db,HttpContext ctx) =>
            Orders.Mutation(db,ctx,"import",b,(q,a)=>Apply(q,a,b)));
    }
    private static async Task<object> Apply(Sql q,Actor a,JsonElement b)
    {
        a.Allow("admin");
        var data=Input.Field(b,"rows");
        if(data.ValueKind!=JsonValueKind.Array || data.GetArrayLength() is <1 or >1000)
            throw new CrmError(400,"Ожидается массив rows из 1–1000 записей согласованного формата.");
        string format=Input.Choice(b,"format","orders-v1","services-v1");
        bool preview=Input.Flag(b,"preview");
        string hash=Security.Hash(format+"\n"+data.GetRawText());
        var previous=await q.Value<string>("SELECT report::text FROM imports WHERE hash=$1",hash);
        if(previous is not null) return new {duplicate=true,preview,report=JsonSerializer.Deserialize<JsonElement>(previous)};
        if(!preview)
        {
            await q.Run("SELECT pg_advisory_xact_lock(0,43)");
            previous=await q.Value<string>("SELECT report::text FROM imports WHERE hash=$1",hash);
            if(previous is not null) return new {duplicate=true,preview,report=JsonSerializer.Deserialize<JsonElement>(previous)};
            if(format=="orders-v1") await q.Run("SELECT next_number FROM order_counter FOR UPDATE");
        }
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors=new List<object>();
        int valid=0,index=0;
        foreach(var row in data.EnumerateArray())
        {
            index++;
            try
            {
                if(format=="orders-v1")
                {
                    int number=Input.Id(row,"number",true)!.Value;
                    if(number>=int.MaxValue) throw new CrmError(400,"Номер слишком большой.");
                    if(!seen.Add(number.ToString())) throw new CrmError(409,"Номер повторяется в файле.");
                    var contact=Input.Id(row,"contact_id",true);
                    var title=Input.Text(row,"title",120,true);
                    var cat=Input.Text(row,"category",80,true);
                    var problem=Input.Text(row,"problem",2000,true);
                    var date=Input.Date(row,"received_at");
                    if(!await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM contacts WHERE id=$1)",contact)) throw new CrmError(400,"Клиент не сопоставлен.");
                    if(await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM orders WHERE id=$1)",number)) throw new CrmError(409,"Номер уже существует.");
                    if(!preview)
                    {
                        await q.Run("""
                            INSERT INTO orders(id,contact_id,manager_id,kind,work_type,title,channel,received_at,category,problem,priority)
                            VALUES($1,$2,$3,'visit','repair',$4,'other',$5,$6,$7,'normal')
                            """,number,contact,a.Id,title,date,cat,problem);
                        await q.Run("UPDATE order_counter SET next_number=greatest(next_number,$1+1)",number);
                        await Orders.Log(q,a,number,"import-order",new {hash,index});
                    }
                }
                else
                {
                    var code=Input.Text(row,"code",70,true);
                    if(!seen.Add(code)) throw new CrmError(409,"Код повторяется в файле.");
                    var name=Input.Text(row,"name",160,true);
                    var cat=Input.Text(row,"category",80,true);
                    var unit=Input.Choice(row,"unit","шт","м","л","г","кг","час");
                    var price=Input.Number(row,"price");
                    if(await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM services WHERE code=$1)",code)) throw new CrmError(409,"Код уже существует.");
                    if(!preview)
                        await q.Run("INSERT INTO services(code,name,category,unit,price) VALUES($1,$2,$3,$4,$5)",code,name,cat,unit,price);
                }
                valid++;
            }
            catch(CrmError error) { errors.Add(new {row=index,error=error.Message}); }
        }
        var report=new {hash,format,valid,inserted=preview?0:valid,errors};
        if(!preview)
        {
            await q.Run("INSERT INTO imports(hash,report) VALUES($1,$2::jsonb)",hash,JsonSerializer.Serialize(report));
            await Orders.Log(q,a,null,"import",report);
        }
        return new {duplicate=false,preview,report};
    }
}
