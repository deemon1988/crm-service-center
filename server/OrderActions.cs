using System.Text.Json;

static partial class Orders
{
    private static async Task<object> Apply(Sql q,Actor a,int id,string act,JsonElement b)
    {
        var order=await Access(q,a,id,true);
        var version=Input.Id(b,"version",true);
        if(version!=order.Get<int>("version"))
            throw new CrmError(409,"Карточку изменил другой сотрудник. Сверьте текущие данные и повторите сохранение.",order);
        var state=order.Get<string>("state");
        int tech=order.Get<int>("tech_id"), manager=order.Get<int>("manager_id");
        if(act is "close" or "return" or "cancel" or "assign" or "review" or "edit" or "transfer" or "receive-device" or "issue" or "public-link" or "revoke-link" or "resume")
            a.Allow("admin","manager");
        if (state is "closed" or "cancelled" && act is not ("reopen" or "issue" or "public-link" or "revoke-link" or "document" or "generate" or "sign" or "payment" or "exclude"))
            throw new CrmError(409,"Заказ завершён или отменён.");
        object? details=null;
        object? value=null;
        switch (act)
        {
            case "edit":
                var deadline=Input.Date(b,"deadline",tech>0);
                var reason=Input.Text(b,"reason",300,true);
                var title=Input.Text(b,"title",120,true);
                var diagnosisDue=Input.Date(b,"diagnosis_due");
                var visitAt=Input.Date(b,"visit_at");
                var address=Input.Text(b,"address",300,order.Get<string>("kind")=="visit");
                var problem=Input.Text(b,"problem",3000,false);
                if(string.IsNullOrWhiteSpace(problem)) problem=order.Get<string?>("problem")??"";
                details=new { oldTitle=order["title"],title,oldDeadline=order["deadline"],deadline,oldDiagnosisDue=order["diagnosis_due"],diagnosisDue,oldVisit=order["visit_at"],visitAt,oldAddress=order["address"],address,reason };
                await q.Run("UPDATE orders SET title=$2,deadline=$3,diagnosis_due=$4,visit_at=$5,address=$6,problem=$7 WHERE id=$1",id,title,deadline,diagnosisDue,visitAt,address,problem);
                break;
            case "assign":
                Require(state,"new","work","parts");
                if(Input.Flag(b,"auto")) await q.Run("SELECT pg_advisory_xact_lock(0,42)");
                int? next=Input.Flag(b,"auto")?await PickTech(q,order.Get<string>("category")):Input.Id(b,"tech_id",true);
                var why=Input.Text(b,"reason",300,tech>0);
                if(next.HasValue)
                {
                    await ValidateTech(q,a,next.Value,order.Get<string>("category"),order["deadline"] as DateTime?,why);
                    await q.Run("UPDATE orders SET tech_id=$2,assigned_at=now() WHERE id=$1",id,next);
                    await Notify(q,id,next.Value,"Вам назначен заказ");
                }
                else await Notify(q,id,manager,"Нет мастера нужной специализации");
                details=new { previous=tech,next,why };
                break;
            case "start":
                Assigned(a,tech);
                Require(state,"new");
                await Change(q,id,"work");
                break;
            case "diagnose":
                Assigned(a,tech);
                Require(state,"work");
                var diagnosis=Input.Text(b,"diagnosis",3000,true);
                var agreement=Input.Text(b,"agreement",500);
                decimal? price=Input.Field(b,"agreed").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null :
                    Input.Number(b,"agreed");
                if(price.HasValue && agreement=="") throw new CrmError(400,"Укажите способ и дату согласования.");
                details=new { previous=order["diagnosis"],diagnosis,oldPrice=order["agreed"],price,agreement };
                await q.Run("UPDATE orders SET diagnosis=$2,agreed=$3,agreement=$4 WHERE id=$1",id,diagnosis,price,agreement);
                break;
            case "need":
                Assigned(a,tech);
                Require(state,"work","parts");
                value=await Inventory.Need(q,a,order,b);
                await Change(q,id,"parts");
                await Notify(q,id,manager,"Запрошены запчасти");
                break;
            case "purchase": case "receipt": case "reserve": case "release": case "issue-part": case "use-part": case "return-part":
                Require(state,"work","parts","new");
                value=await Inventory.Move(q,a,order,act,b);
                details=value;
                break;
            case "resume":
                Require(state,"parts");
                var limitation=Input.Text(b,"reason",500);
                if(await Inventory.HasUnfilled(q,id,false) && limitation=="")
                    throw new CrmError(409,"Обеспечьте заказ деталями или опишите ограничение частичных работ.");
                await Change(q,id,"work");
                if(tech>0) await Notify(q,id,tech,"Заказ возвращён в работу");
                details=new { limitation };
                break;
            case "document": case "line": case "generate": case "sign":
                value=await Documents.Action(q,a,order,act,b);
                break;
            case "payment":
                var amount=Input.Number(b,"amount",-99999999);
                var method=Input.Choice(b,"method","cash","card","transfer","none");
                var note=Input.Text(b,"reason",500,amount<=0);
                if(state is "closed" or "cancelled") a.Allow("admin","manager");
                if(amount==0)
                    await q.Run("UPDATE orders SET payment_note=$2 WHERE id=$1",id,note);
                else
                {
                    if(method=="none") throw new CrmError(400,"Укажите способ оплаты.");
                    if(amount<0)
                    {
                        a.Allow("admin","manager");
                        if(-amount>await Paid(q,id)) throw new CrmError(409,"Возврат больше полученной оплаты.");
                    }
                    await q.Run("INSERT INTO payments(order_id,author_id,amount,method,reason) VALUES($1,$2,$3,$4,$5)",id,a.Id,amount,method,note);
                }
                details=new { amount,method,note };
                break;
            case "submit":
                Assigned(a,tech);
                Require(state,"work");
                var noParts=Input.Flag(b,"no_parts");
                var noPartsReason=Input.Text(b,"reason",500,noParts);
                await ValidateSubmission(q,order,noParts,noPartsReason);
                await q.Run("UPDATE orders SET state='review',review_at=now(),first_review_at=coalesce(first_review_at,now()),performed_at=now() WHERE id=$1",id);
                await Notify(q,id,manager,"Ремонт ожидает вашей проверки");
                details=new {noParts,noPartsReason};
                break;
            case "call":
                var outcome=Input.Choice(b,"outcome","reached","no_answer","unavailable");
                var retry=Input.Date(b,"retry_at",outcome!="reached");
                var callNote=Input.Text(b,"note",1000);
                value=new { call_id=await q.Value<int>("INSERT INTO calls(order_id,author_id,outcome,note,retry_at) VALUES($1,$2,$3,$4,$5) RETURNING id",id,a.Id,outcome,callNote,retry) };
                details=new {outcome,retry,callNote};
                break;
            case "review":
                Require(state,"review");
                var callId=Input.Id(b,"call_id",true);
                if(!await q.Value<bool>("""
                    SELECT EXISTS(SELECT 1 FROM calls c JOIN staff s ON s.id=c.author_id WHERE c.order_id=$1 AND c.id=$2
                    AND c.outcome='reached' AND s.role IN ('admin','manager') AND c.created_at >= (SELECT review_at FROM orders WHERE id=$1))
                    """,id,callId))
                    throw new CrmError(409,"Зафиксируйте состоявшийся звонок менеджера в текущем цикле проверки.");
                var total=Input.Number(b,"total");
                var sentiment=Input.Choice(b,"sentiment","positive","negative","neutral");
                var comment=Input.Text(b,"note",1000,sentiment=="negative");
                var resolution=Input.Text(b,"resolution",1000);
                var verified=Input.Flag(b,"verified");
                await q.Run("INSERT INTO reviews(order_id,author_id,call_id,total,sentiment,note,verified,resolution) VALUES($1,$2,$3,$4,$5,$6,$7,$8)",id,a.Id,callId,total,sentiment,comment,verified,resolution);
                details=new {total,sentiment,verified,resolution};
                break;
            case "close":
                Require(state,"review");
                var review=await q.One("SELECT * FROM reviews WHERE order_id=$1 AND created_at >= $2 ORDER BY id DESC LIMIT 1",id,order["review_at"])
                    ?? throw new CrmError(409,"Не заполнена проверка менеджером.");
                if(!review.Get<bool>("verified")) throw new CrmError(409,"Подтвердите проверку документов.");
                var paid=await Paid(q,id);
                var actTotal=await Documents.Total(q,id);
                if((paid!=review.Get<decimal>("total") || paid!=actTotal || review.Get<string>("sentiment")=="negative") && review.Get<string>("resolution")=="")
                    throw new CrmError(409,"Укажите решение по расхождению, долгу или претензии.");
                await q.Run("UPDATE orders SET state='closed',closed_at=now() WHERE id=$1",id);
                if(order.Get<string>("kind")=="workshop") await Notify(q,id,manager,"Устройство ожидает выдачи");
                break;
            case "return":
                Require(state,"review");
                details=new {reason=Input.Text(b,"reason",1000,true)};
                await Change(q,id,Input.Flag(b,"wait_parts")?"parts":"work");
                if(tech>0) await Notify(q,id,tech,"Заказ возвращён на доработку");
                break;
            case "reopen":
                a.Allow("admin");
                Require(state,"closed");
                if(order["issued_at"] is not null) throw new CrmError(409,"Для уже выданной техники создайте повторный заказ.");
                details=new {reason=Input.Text(b,"reason",1000,true)};
                await q.Run("UPDATE orders SET state='work',closed_at=NULL WHERE id=$1",id);
                break;
            case "exclude":
                a.Allow("admin");
                details=new {reason=Input.Text(b,"reason",1000,true)};
                await q.Run("UPDATE orders SET excluded=$2 WHERE id=$1",id,Input.Flag(b,"excluded"));
                break;
            case "cancel":
                var cancel=Input.Text(b,"reason",1000,true);
                var outcomeMoney=Input.Choice(b,"money","retain","refund");
                var devices=Input.Text(b,"device_resolution",500,order.Get<string>("kind")=="workshop");
                var parts=Input.Text(b,"parts_resolution",500,await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM needs WHERE order_id=$1)",id));
                if(outcomeMoney=="refund" && await Paid(q,id) is var balance && balance>0)
                    await q.Run("INSERT INTO payments(order_id,author_id,amount,method,reason) VALUES($1,$2,$3,$4,$5)",id,a.Id,-balance,Input.Choice(b,"refund_method","cash","card","transfer"),cancel);
                await Inventory.ReleaseAll(q,a,id,cancel);
                await Change(q,id,"cancelled");
                details=new {cancel,outcomeMoney,devices,parts};
                break;
            case "transfer":
                Workshop(order);
                string to=Input.Text(b,"to_location",100,true);
                var transferReason=Input.Text(b,"reason",500,true);
                var from=order.Get<string>("location");
                if(to.Equals(from,StringComparison.OrdinalIgnoreCase)) throw new CrmError(400,"Выберите другое место назначения.");
                await q.Run("INSERT INTO transfers(order_id,from_location,to_location,author_id,reason) VALUES($1,$2,$3,$4,$5)",id,from,to,a.Id,transferReason);
                details=new {from,to,transferReason};
                break;
            case "receive-device":
                Workshop(order);
                var transfer=await q.One("UPDATE transfers SET recipient_id=$2,received_at=now() WHERE order_id=$1 AND received_at IS NULL RETURNING to_location",id,a.Id)
                    ?? throw new CrmError(409,"Нет незавершённой перевозки.");
                await q.Run("UPDATE orders SET location=$2 WHERE id=$1",id,transfer.Get<string>("to_location"));
                details=transfer;
                break;
            case "issue":
                Workshop(order);
                if(await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM transfers WHERE order_id=$1 AND received_at IS NULL)",id))
                    throw new CrmError(409,"Сначала подтвердите получение из перевозки.");
                var recipient=Input.Text(b,"recipient",160,true);
                var releaseReason=Input.Text(b,"reason",500);
                if((state!="closed" || await Paid(q,id)<await Documents.Total(q,id)) && (a.Role!="admin" || releaseReason==""))
                    throw new CrmError(409,"Выдача до закрытия или с долгом требует решения руководителя.");
                var issueDoc=await q.One("SELECT id FROM documents WHERE order_id=$1 AND kind='issue' AND state='signed' ORDER BY id DESC LIMIT 1",id);
                if(issueDoc is null) throw new CrmError(409,"Приложите подписанный документ выдачи.");
                await q.Run("UPDATE orders SET issued_at=now(),location='Выдано клиенту' WHERE id=$1",id);
                details=new {recipient,releaseReason,doc=issueDoc["id"]};
                break;
            case "public-link":
                string token=Security.Token();
                await q.Run("UPDATE orders SET public_hash=$2 WHERE id=$1",id,Security.Hash(token));
                value=new { path="/status/"+token };
                break;
            case "revoke-link":
                await q.Run("UPDATE orders SET public_hash=NULL WHERE id=$1",id);
                break;
            default: throw new CrmError(404,"Действие не найдено.");
        }
        var updated=await q.Value<int>("UPDATE orders SET version=version+1,updated_at=now() WHERE id=$1 RETURNING version",id);
        await Log(q,a,id,act,details??new { state, value=act=="public-link"?null:value });
        return new { id,version=updated,value };
    }

    private static async Task ValidateSubmission(Sql q,Row o,bool noParts,string reason)
    {
        int id=o.Get<int>("id");
        var missing=new List<string>();
        if(o.Get<string>("kind")=="workshop" && o.Get<string>("diagnosis")=="") missing.Add("завершите диагностику");
        var doc=await q.One("""
            SELECT id,state,signed_file,(SELECT count(*) FROM doc_lines WHERE doc_id=d.id AND movement_id IS NULL) AS work
            FROM documents d WHERE order_id=$1 AND kind='work' ORDER BY id DESC LIMIT 1
            """,id);
        if(doc is null || doc.Get<long>("work")==0) missing.Add("сохраните выполненные работы в акте");
        if(doc is null || doc.Get<string>("state")!="signed" || doc["signed_file"] is null) missing.Add("приложите фото или скан подписанного акта");
        if(doc is not null && await q.Value<bool>("""
            SELECT EXISTS(SELECT 1 FROM stock s WHERE s.order_id=$1 AND s.kind='use'
              AND NOT EXISTS(SELECT 1 FROM doc_lines l WHERE l.doc_id=$2 AND l.movement_id=s.id))
            """,id,doc["id"])) missing.Add("включите все списанные детали в актуальную версию акта");
        bool used=await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM stock WHERE order_id=$1 AND kind='use')",id);
        bool hasNeed=await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM needs WHERE order_id=$1)",id);
        if(await Inventory.HasUnfilled(q,id,true) || noParts && (used || hasNeed) || !used && (!noParts || reason==""))
            missing.Add("спишите заявленные материалы или укажите причину ремонта без деталей");
        if(await Paid(q,id)<=0 && o.Get<string>("payment_note")=="") missing.Add("внесите оплату или причину отсутствия");
        if(missing.Count>0) throw new CrmError(409,string.Join("; ",missing)+".");
    }
}
