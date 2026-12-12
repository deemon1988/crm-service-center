using System.Globalization;
using System.Text;
using Npgsql;

static class Reports
{
    internal static void Map(RouteGroupBuilder r)
    {
        r.MapGet("/reports",async (NpgsqlDataSource db,HttpContext ctx,int? staff,string? sentiment,DateTimeOffset? from,DateTimeOffset? to,bool? disputed,bool? csv)=>
        {
            var a=Actor.From(ctx);
            a.Allow("admin","manager");
            int subject=a.Role=="admin"?staff??0:a.Id;
            if(sentiment is not (null or "" or "positive" or "negative" or "neutral")) throw new CrmError(400,"Неизвестный тип отзыва.");
            await using var q=await Sql.Open(db);
            var rows=await q.Rows("""
                SELECT r.id,o.id AS order_id,c.name AS client,c.company,o.work_type,s.name AS manager,
                  r.total AS client_total,p.amount AS paid,r.sentiment,r.note,r.resolution,r.verified,cl.created_at AS called_at,r.created_at
                FROM reviews r JOIN orders o ON o.id=r.order_id JOIN contacts c ON c.id=o.contact_id
                  JOIN staff s ON s.id=r.author_id JOIN calls cl ON cl.id=r.call_id
                  CROSS JOIN LATERAL (SELECT coalesce(sum(amount),0) AS amount FROM payments WHERE order_id=o.id AND created_at<=r.created_at) p
                WHERE ($1=0 OR r.author_id=$1) AND ($2='' OR r.sentiment=$2)
                 AND ($3::timestamptz IS NULL OR r.created_at >= $3) AND ($4::timestamptz IS NULL OR r.created_at < $4)
                 AND (NOT $5 OR p.amount<>r.total OR r.sentiment='negative')
                ORDER BY r.id DESC LIMIT 10000
                """,subject,sentiment??"",from?.UtcDateTime,to?.UtcDateTime,disputed==true);
            if(csv!=true) return Results.Ok(rows);
            await Orders.Log(q,a,null,"export-reports",new {subject,sentiment,from,to,disputed,count=rows.Count});
            string[] headings=["Отчёт","Заказ","Клиент","Компания","Вид работ","Менеджер","Со слов клиента","Получено","Отзыв","Комментарий","Решение","Проверено","Звонок","Создано"];
            string output=string.Join(';',headings)+"\r\n"+string.Join("\r\n",rows.Select(row=>string.Join(';',row.Values.Select(Cell))));
            return Results.File(Encoding.UTF8.GetBytes("\uFEFF"+output),"text/csv",$"reports-{DateTime.UtcNow:yyyyMMdd}.csv");
        });
        r.MapGet("/kpi",async (NpgsqlDataSource db,HttpContext ctx,DateTimeOffset? from,DateTimeOffset? to)=>
        {
            var a=Actor.From(ctx);
            var start=from?.UtcDateTime??new DateTime(DateTime.UtcNow.Year,DateTime.UtcNow.Month,1,0,0,0,DateTimeKind.Utc);
            var end=to?.UtcDateTime??start.AddMonths(1);
            if(end<=start || end-start>TimeSpan.FromDays(370)) throw new CrmError(400,"Проверьте период KPI.");
            await using var q=await Sql.Open(db);
            var rows=await q.Rows("""
              WITH scope AS (SELECT * FROM orders WHERE NOT excluded AND state<>'cancelled' AND
                 ($1=0 OR ($2='manager' AND manager_id=$1) OR ($2='tech' AND tech_id=$1))),
              cases AS (
                SELECT o.manager_id AS employee,'intake' AS metric,30 AS weight,o.received_at AS period,
                  o.received_at+interval '15 minutes' due,o.assigned_at done,NULL::boolean AS quality FROM scope o
                UNION ALL SELECT o.manager_id,'sourcing',30,n.created_at,n.created_at+interval '4 hours',
                    CASE WHEN bool_and(i.ordered_at IS NOT NULL) THEN max(i.ordered_at) END,NULL
                    FROM scope o JOIN needs n ON n.order_id=o.id JOIN need_items i ON i.need_id=n.id GROUP BY o.manager_id,n.id
                UNION ALL SELECT o.manager_id,'checking',25,o.first_review_at,o.first_review_at+interval '24 hours',o.closed_at,NULL
                    FROM scope o WHERE o.first_review_at IS NOT NULL
                UNION ALL SELECT o.manager_id,'completeness',15,o.closed_at,o.closed_at,o.closed_at,coalesce(r.verified,false)
                    FROM scope o LEFT JOIN LATERAL(SELECT verified FROM reviews WHERE order_id=o.id ORDER BY id DESC LIMIT 1) r ON true WHERE o.state='closed'
                UNION ALL SELECT o.tech_id,'contact',25,o.assigned_at,o.assigned_at+interval '30 minutes',
                    (SELECT min(created_at) FROM calls WHERE order_id=o.id AND author_id=o.tech_id AND outcome='reached' AND created_at>=o.assigned_at),NULL
                    FROM scope o WHERE o.tech_id IS NOT NULL
                UNION ALL SELECT o.tech_id,'deadline',35,o.deadline,o.deadline+coalesce(
                    (SELECT sum(greatest(interval '0 seconds',coalesce(
                      (SELECT min(e.created_at) FROM audit e WHERE e.order_id=o.id AND e.created_at>=p.created_at AND e.action='resume'),
                      coalesce(o.first_review_at,now()))-p.created_at))
                    FROM audit p WHERE p.order_id=o.id AND p.action='need' AND p.details->>'state'<>'parts'
                        AND p.created_at<=coalesce(o.first_review_at,now())),interval '0 seconds'),o.first_review_at,NULL
                    FROM scope o WHERE o.tech_id IS NOT NULL
                UNION ALL SELECT o.tech_id,'payment',25,o.closed_at,o.closed_at,o.closed_at,
                    coalesce(r.total=p.amount AND r.total=d.amount AND (o.agreed=d.amount OR o.agreed IS NULL),false)
                    FROM scope o LEFT JOIN LATERAL(SELECT total FROM reviews WHERE order_id=o.id ORDER BY id DESC LIMIT 1) r ON true
                    CROSS JOIN LATERAL(SELECT coalesce(sum(amount),0) amount FROM payments WHERE order_id=o.id AND created_at<=o.closed_at) p
                    CROSS JOIN LATERAL(SELECT coalesce(sum(round(qty*price,2)),0) amount FROM doc_lines WHERE doc_id=
                       (SELECT id FROM documents WHERE order_id=o.id AND kind='work' AND state='signed' AND generated_at<=o.closed_at ORDER BY id DESC LIMIT 1)) d
                    WHERE o.tech_id IS NOT NULL AND o.state='closed'
                UNION ALL SELECT o.tech_id,'quality',15,o.closed_at,o.closed_at,o.closed_at,coalesce(r.sentiment='positive',false)
                    FROM scope o LEFT JOIN LATERAL(SELECT sentiment FROM reviews WHERE order_id=o.id ORDER BY id DESC LIMIT 1) r ON true
                    WHERE o.tech_id IS NOT NULL AND o.state='closed'
              ), counts AS (
                SELECT c.employee,s.name,c.metric,c.weight,
                    count(*) FILTER(WHERE due IS NULL) AS missing,
                    count(*) FILTER(WHERE due IS NOT NULL AND done IS NULL AND due>=now()) AS waiting,
                    count(*) FILTER(WHERE due IS NOT NULL AND (done IS NOT NULL OR due<now()) AND coalesce(quality,done<=due,false)) AS success,
                    count(*) FILTER(WHERE due IS NOT NULL AND (done IS NOT NULL OR due<now())) AS evaluated
                FROM cases c JOIN staff s ON s.id=c.employee WHERE ($1=0 OR c.employee=$1)
                    AND (period IS NULL OR period>=$3 AND period<$4)
                GROUP BY c.employee,s.name,c.metric,c.weight
              )
              SELECT *,round(100.0*success/nullif(evaluated,0),2) AS score,
                round(sum(weight*100.0*success/nullif(evaluated,0)) OVER(PARTITION BY employee)/
                      nullif(sum(weight) FILTER(WHERE evaluated>0) OVER(PARTITION BY employee),0),2) AS overall
              FROM counts ORDER BY name,metric
              """,a.Role=="admin"?0:a.Id,a.Role,start,end);
            return new { from=start,to=end,rule="Демонстрационные календарные нормативы ТЗ v1.0",rows };
        });
    }
    private static string Cell(object? value)
    {
        var t=value switch { null=>"", DateTime date=>date.ToString("O"), IFormattable v=>v.ToString(null,CultureInfo.InvariantCulture),_=>value.ToString()??"" };
        if(t.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@' || t.StartsWith('\t')) t="'"+t;
        return "\""+t.Replace("\"","\"\"")+"\"";
    }
}
