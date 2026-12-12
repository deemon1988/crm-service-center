using System.Text.Json;

static class Inventory
{
    internal static async Task<object> Need(Sql q,Actor a,Row order,JsonElement b)
    {
        int id=order.Get<int>("id");
        var note=Input.Text(b,"diagnosis",3000,true);
        var items=Input.Field(b,"items");
        if(items.ValueKind!=JsonValueKind.Array || items.GetArrayLength() is <1 or >30)
            throw new CrmError(400,"Добавьте от 1 до 30 позиций.");
        int doc=await Documents.Draft(q,a,id,"defect",note,true);
        int need=await q.Value<int>("INSERT INTO needs(order_id,doc_id,author_id) VALUES($1,$2,$3) RETURNING id",id,doc,a.Id);
        var lines=new List<string>();
        foreach(var item in items.EnumerateArray())
        {
            var product=Input.Id(item,"product_id");
            var productRow=product.HasValue?await Product(q,product.Value,false):null;
            var name=productRow?.Get<string>("name")??Input.Text(item,"name",160,true);
            var qty=Quantity(item,productRow?.Get<string>("unit")??"шт");
            await q.Run("INSERT INTO need_items(need_id,product_id,name,qty) VALUES($1,$2,$3,$4)",need,product,name,qty);
            lines.Add($"{name} · {qty}");
        }
        await q.Run("UPDATE orders SET diagnosis=$2 WHERE id=$1",id,note);
        await Documents.Generate(q,order,doc,"defect",note,lines);
        return new { need_id=need,doc_id=doc };
    }

    internal static Task<bool> HasUnfilled(Sql q,int id,bool usedOnly) => q.Value<bool>("""
      SELECT EXISTS(
        SELECT 1 FROM need_items i JOIN needs n ON n.id=i.need_id WHERE n.order_id=$1
        GROUP BY i.product_id HAVING i.product_id IS NULL OR sum(i.qty)>
          (SELECT coalesce(sum(CASE WHEN s.kind='return' THEN -s.qty ELSE s.qty END),0) FROM stock s
           WHERE s.order_id=$1 AND s.product_id=i.product_id AND
             (($2 AND s.kind='use') OR (NOT $2 AND (s.kind IN ('issue','return') OR (s.kind='use' AND s.location='main'))))) +
          (SELECT CASE WHEN $2 THEN 0 ELSE coalesce(sum(r.qty),0) END FROM reserves r WHERE r.order_id=$1 AND r.product_id=i.product_id)
      )
      """,id,usedOnly);

    internal static async Task<object> Move(Sql q,Actor a,Row o,string action,JsonElement b)
    {
        int id=o.Get<int>("id"), tech=o.Get<int>("tech_id");
        if(action is "purchase" or "receipt" or "reserve" or "release" or "issue-part") a.Stock();
        if(action is "use-part" or "return-part") a.Allow("admin","tech");
        if(action is "purchase" or "receipt")
        {
            var item=Input.Id(b,"item_id",true);
            var line=await q.One("SELECT i.* FROM need_items i JOIN needs n ON n.id=i.need_id WHERE i.id=$1 AND n.order_id=$2 FOR UPDATE OF i",item,id)
                ?? throw new CrmError(404,"Позиция потребности не найдена.");
            if(action=="purchase")
            {
                var supplier=Input.Id(b,"supplier_id",true);
                if(!await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM suppliers WHERE id=$1)",supplier))
                    throw new CrmError(400,"Выберите поставщика.");
                int? productId=Input.Id(b,"product_id");
                if(line["product_id"] is null && productId.HasValue)
                {
                    var linked=await Product(q,productId.Value,false);
                    if(linked.Get<string>("unit")=="шт" && Math.Truncate(line.Get<decimal>("qty"))!=line.Get<decimal>("qty"))
                        throw new CrmError(400,"Для штучного товара требуется целое количество.");
                }
                await q.Run("UPDATE need_items SET supplier_id=$2,expected_at=$3,ordered_at=coalesce(ordered_at,now()),product_id=coalesce(product_id,$4) WHERE id=$1",item,supplier,Input.Date(b,"expected_at",true),productId);
                return new { item,supplier };
            }
            if(line["ordered_at"] is null || line["product_id"] is null)
                throw new CrmError(409,"Сначала оформите закупку и укажите товар.");
            int product=line.Get<int>("product_id");
            var p=await Product(q,product,true);
            var qty=Quantity(b,p.Get<string>("unit"));
            if(qty>line.Get<decimal>("qty")-line.Get<decimal>("received"))
                throw new CrmError(409,"Количество больше неполученного остатка.");
            await q.Run("UPDATE need_items SET received=received+$2 WHERE id=$1",item,qty);
            await Balance(q,product,"main",qty);
            var movement=await Record(q,a,product,id,"arrival",qty,"main",p.Get<decimal>("retail"),"",item);
            if(tech>0) await Orders.Notify(q,id,tech,"Детали поступили на склад");
            return new { movement,qty,item };
        }

        int pid=Input.Id(b,"product_id",true)!.Value;
        var prod=await Product(q,pid,true);
        decimal count=Quantity(b,prod.Get<string>("unit"));
        decimal retail=prod.Get<decimal>("retail");
        decimal reserved=await q.Value<decimal>("SELECT qty FROM reserves WHERE order_id=$1 AND product_id=$2",id,pid);
        decimal available=await q.Value<decimal>("""
            SELECT coalesce((SELECT qty FROM balances WHERE product_id=$1 AND location='main'),0)-
              coalesce((SELECT sum(qty) FROM reserves WHERE product_id=$1),0)
            """,pid);
        string location="main";
        string kind=action;
        switch(action)
        {
            case "reserve":
                Enough(available,count);
                await Reserve(q,id,pid,reserved+count);
                break;
            case "release":
                Enough(reserved,count);
                await Reserve(q,id,pid,reserved-count);
                break;
            case "issue-part":
                if(tech==0) throw new CrmError(409,"Назначьте мастера.");
                Enough(available+reserved,count);
                await Reserve(q,id,pid,Math.Max(0,reserved-count));
                await Balance(q,pid,"main",-count);
                location=$"tech:{tech}";
                await Balance(q,pid,location,count);
                kind="issue";
                break;
            case "use-part":
                if(tech==0) throw new CrmError(409,"Назначьте мастера.");
                decimal issued=await Issued(q,id,pid,tech);
                if(issued>0)
                {
                    Enough(issued,count);
                    location=$"tech:{tech}";
                }
                else
                {
                    Enough(available+reserved,count);
                    await Reserve(q,id,pid,Math.Max(0,reserved-count));
                }
                await Balance(q,pid,location,-count);
                kind="use";
                break;
            case "return-part":
                if(tech==0) throw new CrmError(409,"Назначьте мастера.");
                Enough(await Issued(q,id,pid,tech),count);
                location=$"tech:{tech}";
                await Balance(q,pid,location,-count);
                await Balance(q,pid,"main",count);
                kind="return";
                break;
        }
        var why=Input.Text(b,"reason",500,action is "release" or "return-part");
        var movementId=await Record(q,a,pid,id,kind,count,location,retail,why);
        return new { movement_id=movementId,qty=count,product_id=pid,kind,location };
    }

    private static Task<decimal> Issued(Sql q,int order,int product,int tech) => q.Value<decimal>("""
      SELECT coalesce(sum(CASE WHEN kind='issue' THEN qty ELSE -qty END),0)
      FROM stock WHERE order_id=$1 AND product_id=$2 AND location=$3 AND kind IN ('issue','use','return')
      """,order,product,$"tech:{tech}");
    private static Task Reserve(Sql q,int order,int product,decimal qty) => q.Run("""
      INSERT INTO reserves(order_id,product_id,qty) VALUES($1,$2,$3)
      ON CONFLICT(order_id,product_id) DO UPDATE SET qty=excluded.qty
      """,order,product,qty);
    internal static async Task ReleaseAll(Sql q,Actor a,int order,string reason)
    {
        var reserves=await q.Rows("SELECT product_id,qty FROM reserves WHERE order_id=$1 AND qty>0 ORDER BY product_id",order);
        foreach(var r in reserves)
        {
            int product=r.Get<int>("product_id");
            var p=await Product(q,product,true);
            await Reserve(q,order,product,0);
            await Record(q,a,product,order,"release",r.Get<decimal>("qty"),"main",p.Get<decimal>("retail"),reason);
        }
    }
    internal static async Task<Row> Product(Sql q,int id,bool locked) =>
        await q.One("SELECT * FROM products WHERE id=$1"+(locked?" FOR UPDATE":""),id) ?? throw new CrmError(400,"Товар не найден.");
    internal static decimal Quantity(JsonElement b,string unit) => Input.Number(b,"qty",0.001m,999999,unit=="шт"?0:3);
    internal static void Enough(decimal available,decimal requested)
    {
        if(available<requested) throw new CrmError(409,$"Недостаточно доступных деталей. Доступно: {available:0.###}.");
    }
    internal static async Task Balance(Sql q,int product,string location,decimal delta)
    {
        await q.Run("INSERT INTO balances(product_id,location,qty) VALUES($1,$2,0) ON CONFLICT DO NOTHING",product,location);
        if(await q.Run("UPDATE balances SET qty=qty+$3 WHERE product_id=$1 AND location=$2 AND qty+$3>=0",product,location,delta)==0)
            throw new CrmError(409,"Операция превысила фактический остаток.");
    }
    internal static Task<int> Record(Sql q,Actor a,int product,int? order,string type,decimal qty,string location,decimal retail,string reason,int? item=null) =>
        q.Value<int>("INSERT INTO stock(product_id,order_id,need_item_id,author_id,kind,qty,location,retail,reason) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) RETURNING id",
            product,order,item,a.Id,type,qty,location,retail,reason);
}
