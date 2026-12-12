using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

sealed class NotificationWorker(NpgsqlDataSource db, IConfiguration configuration, ILogger<NotificationWorker> logger) : BackgroundService
{
    private readonly HttpClient http = new(new HttpClientHandler {AllowAutoRedirect=false}) {Timeout=TimeSpan.FromSeconds(15)};
    protected override async Task ExecuteAsync(CancellationToken cancellation)
    {
        bool demo=configuration["CRM_DEMO"]=="1";
        var endpoints=new Dictionary<string,(Uri uri,string secret)>();
        foreach(var channel in new[]{"email","sms","messenger"})
        {
            string key="CRM_"+channel.ToUpperInvariant();
            if(!Uri.TryCreate(configuration[key+"_GATEWAY"],UriKind.Absolute,out var endpoint)) continue;
            if(endpoint.Scheme!="https" && !(demo && endpoint.IsLoopback && endpoint.Scheme=="http"))
                throw new InvalidOperationException($"{key}_GATEWAY requires HTTPS.");
            var secret=configuration[key+"_GATEWAY_TOKEN"];
            if(string.IsNullOrEmpty(secret)) throw new InvalidOperationException($"Set {key}_GATEWAY_TOKEN.");
            endpoints[channel]=(endpoint,secret);
        }
        if(endpoints.Count==0)return;
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(3));
        do
        {
            foreach(var (channel,target) in endpoints)
            {
                try { await Deliver(channel,target.uri,target.secret,cancellation); }
                catch(OperationCanceledException) when(cancellation.IsCancellationRequested) { return; }
                catch(Exception e) { logger.LogWarning("Notification worker check failed with {ErrorType}.",e.GetType().Name); }
            }
        }while(await timer.WaitForNextTickAsync(cancellation));
    }

    private async Task Deliver(string channel,Uri uri,string secret,CancellationToken cancel)
    {
        await using var q=await Sql.Open(db);
        var lease=Guid.NewGuid();
        var row=await q.One("""
            WITH candidate AS (
              SELECT id FROM outbox WHERE channel=$1 AND next_attempt<=now() AND (
                status IN ('queued','error') AND attempts<5 OR status='sending')
              ORDER BY next_attempt,id LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE outbox b SET status='sending',lease=$2,
              attempts=least(attempts+1,5),next_attempt=now()+interval '1 minute'
            FROM candidate WHERE b.id=candidate.id RETURNING b.*
            """,channel,lease);
        if(row is null)return;
        Guid id=row.Get<Guid>("id");
        int attempts=row.Get<int>("attempts");
        string status="error";
        string error="";
        string? providerId=null;
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,uri);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",secret);
            request.Headers.Add("Idempotency-Key",id.ToString());
            request.Content=JsonContent.Create(new {
                id,channel,recipient=row.Get<string>("recipient"),text=row.Get<string>("message")
            });
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
            if(!response.IsSuccessStatusCode)
                error=$"HTTP {(int)response.StatusCode}";
            else
            {
                var result=await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken:cancel);
                var state=Input.Text(result,"status",30,true);
                providerId=Input.Text(result,"provider_id",120,true);
                if(state is not ("accepted" or "delivered")) throw new CrmError(400,"Unconfirmed gateway result");
                status=state;
            }
        }
        catch(OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch(Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException or CrmError or NotSupportedException)
        { error=e is HttpRequestException {StatusCode: HttpStatusCode.TooManyRequests}?"Rate limit":e.GetType().Name; }
        await q.Begin();
        int updated=await q.Run("""
            UPDATE outbox SET status=$2,provider_id=$3,last_error=$4,lease=NULL,
              next_attempt=now()+make_interval(secs=>least(900,power(2,attempts)::int*5))
            WHERE id=$1 AND lease=$5
            """,id,status,providerId,error,lease);
        if(updated>0 && status=="error" && attempts==5)
        {
            var order=await q.One("SELECT manager_id FROM orders WHERE id=$1",row["order_id"]);
            if(order is not null) await Orders.Notify(q,row.Get<int>("order_id"),order.Get<int>("manager_id"),"Не удалось отправить уведомление клиенту");
        }
        await q.Commit();
    }
}
