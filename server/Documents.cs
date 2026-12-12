using System.Text.Json;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using ZXing;
using ZXing.OneD;

static class Documents
{
    internal static async Task<int> Draft(Sql q,Actor a,int id,string kind,string reason,bool fresh=false)
    {
        var old=await q.One("SELECT id,state,revision FROM documents WHERE order_id=$1 AND kind=$2 ORDER BY revision DESC LIMIT 1",id,kind);
        if(old is not null && old.Get<string>("state")=="draft" && !fresh) return old.Get<int>("id");
        if(old is not null && reason=="") throw new CrmError(409,"Укажите причину создания новой версии документа.");
        int doc=await q.Value<int>("""
           INSERT INTO documents(order_id,kind,parent_id,revision,author_id,reason)
           VALUES($1,$2,$3,$4,$5,$6) RETURNING id
           """,id,kind,old?["id"],(old?.Get<int>("revision")??0)+1,a.Id,reason);
        if(old is not null && kind=="work")
            await q.Run("INSERT INTO doc_lines(doc_id,name,unit,qty,price) SELECT $1,name,unit,qty,price FROM doc_lines WHERE doc_id=$2 AND movement_id IS NULL",doc,old["id"]);
        return doc;
    }
    internal static async Task<object> Action(Sql q,Actor a,Row order,string action,JsonElement b)
    {
        int id=order.Get<int>("id");
        string state=order.Get<string>("state");
        if(action=="document")
        {
            string type=Input.Choice(b,"kind","work","receipt","issue","defect");
            if(type is "receipt" or "issue") a.Allow("admin","manager");
            if(type is "work" or "defect") Orders.Require(state,"new","work","parts");
            if(type is "receipt" or "issue" && order.Get<string>("kind")!="workshop")
                throw new CrmError(409,"Документ предусмотрен для приёма в мастерской.");
            int docId=await Draft(q,a,id,type,Input.Text(b,"reason",500));
            return new { doc_id=docId,kind=type };
        }
        var doc=Input.Id(b,"doc_id",true)!.Value;
        var row=await q.One("SELECT kind,state FROM documents WHERE id=$1 AND order_id=$2",doc,id)
            ?? throw new CrmError(404,"Документ не найден.");
        var kind=row.Get<string>("kind");
        if(kind is "receipt" or "issue") a.Allow("admin","manager");
        if(kind is "work" or "defect") Orders.Require(state,"new","work","parts");
        if(action=="sign")
        {
            if(row.Get<string>("state")!="generated") throw new CrmError(409,"Сначала сформируйте документ.");
            var file=Input.GuidField(b,"file_id");
            if(!await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM files WHERE id=$1 AND order_id=$2 AND kind=$3)",file,id,kind=="issue"?"issue":"signed"))
                throw new CrmError(400,"Выберите файл подписи, прикреплённый к этому заказу.");
            await q.Run("UPDATE documents SET state='signed',signed_file=$2 WHERE id=$1",doc,file);
            return new {doc_id=doc,file_id=file};
        }
        if(row.Get<string>("state")!="draft")
        {
            if(action=="generate") return new {doc_id=doc};
            throw new CrmError(409,"Сформированный документ можно изменить только новой версией.");
        }
        if(action=="line")
        {
            if(kind!="work") throw new CrmError(400,"Услуги добавляются в акт выполненных работ.");
            int? lineId=Input.Id(b,"remove_line_id");
            if(lineId.HasValue)
            {
                if(await q.Run("DELETE FROM doc_lines WHERE id=$1 AND doc_id=$2 AND movement_id IS NULL",lineId,doc)==0)
                    throw new CrmError(404,"Строка не найдена.");
                return new {doc_id=doc};
            }
            var service=await q.One("SELECT * FROM services WHERE id=$1 AND active",Input.Id(b,"service_id",true))
                ?? throw new CrmError(400,"Действующая услуга не найдена.");
            var qty=Inventory.Quantity(b,service.Get<string>("unit"));
            if(service.Get<decimal>("price")==0) Input.Text(b,"reason",500,true);
            await q.Run("INSERT INTO doc_lines(doc_id,name,unit,qty,price) VALUES($1,$2,$3,$4,$5)",doc,service["name"],service["unit"],qty,service["price"]);
            return new {doc_id=doc, reason=Input.Text(b,"reason",500)};
        }
        if(kind=="work")
        {
            if(!await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM doc_lines WHERE doc_id=$1 AND movement_id IS NULL)",doc))
                throw new CrmError(409,"Добавьте выполненные работы.");
            await q.Run("""
                INSERT INTO doc_lines(doc_id,name,unit,qty,price,movement_id)
                SELECT $1,p.name,p.unit,s.qty,s.retail,s.id FROM stock s JOIN products p ON p.id=s.product_id
                WHERE s.order_id=$2 AND s.kind='use' ON CONFLICT(doc_id,movement_id) DO NOTHING
                """,doc,id);
            var amount=await q.Value<decimal>("SELECT coalesce(sum(round(qty*price,2)),0) FROM doc_lines WHERE doc_id=$1",doc);
            if(amount>0 && order["agreed"] is decimal agreed && agreed!=amount)
                throw new CrmError(409,"Сумма акта отличается от согласованной. Обновите согласование.");
        }
        var note=kind=="issue"?Input.Text(b,"recipient",160,true):Input.Text(b,"note",1000);
        await Generate(q,order,doc,kind,note,[]);
        return new {doc_id=doc};
    }
    internal static async Task Generate(Sql q,Row o,int doc,string kind,string note,List<string> extra)
    {
        var settings=(await q.Rows("SELECT * FROM settings")).ToDictionary(row=>row.Get<string>("key"),row=>row.Get<string>("value"));
        string service=settings.GetValueOrDefault("service_name","");
        string terms=settings.GetValueOrDefault("service_terms","");
        if(kind=="receipt" && (service=="" || terms=="")) throw new CrmError(409,"Заполните реквизиты и утверждённые условия в настройках.");
        if(kind=="receipt" && !await q.Value<bool>("SELECT EXISTS(SELECT 1 FROM files WHERE order_id=$1 AND kind='intake')",o["id"]))
            throw new CrmError(409,"Для квитанции приложите фото осмотра.");
        var lines=await q.Rows("SELECT name,unit,qty,price,round(qty*price,2) AS amount FROM doc_lines WHERE doc_id=$1 ORDER BY id",doc);
        decimal total=lines.Sum(line=>line.Get<decimal>("amount"));
        var revision=await q.Value<int>("SELECT revision FROM documents WHERE id=$1",doc);
        var stamp=DateTime.UtcNow;
        var bytes=Printouts.Act(o,doc,revision,kind,service,terms,note,lines,extra,total,stamp);
        var snapshot=new { service,terms,note,lines,extra,total,stamp,revision,template_version=1,
            client=o["client"],company=o["company"],address=o["address"],category=o["category"],model=o["model"],serial=o["serial"] };
        await q.Run("UPDATE documents SET state='generated',pdf=$2,snapshot=$3::jsonb,generated_at=$4 WHERE id=$1",doc,bytes,JsonSerializer.Serialize(snapshot),stamp);
    }
    internal static Task<decimal> Total(Sql q,int order) => q.Value<decimal>("""
        SELECT coalesce(sum(round(qty*price,2)),0) FROM doc_lines WHERE doc_id=
          (SELECT id FROM documents WHERE order_id=$1 AND kind='work' AND state='signed' ORDER BY id DESC LIMIT 1)
        """,order);
}

static class Printouts
{
    private static readonly object FontLock=new();
    private static void Fonts()
    {
        lock(FontLock)
            if(GlobalFontSettings.FontResolver is null) GlobalFontSettings.FontResolver=new CrmFont();
    }
    private sealed class CrmFont : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName,bool isBold,bool isItalic) => new("crm");
        public byte[] GetFont(string faceName)
        {
            var path=Environment.GetEnvironmentVariable("CRM_FONT") ??
                (OperatingSystem.IsWindows()?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts),"arial.ttf"):"/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf");
            return File.ReadAllBytes(path);
        }
    }
    internal static byte[] Act(Row o,int number,int revision,string kind,string service,string terms,string note,List<Row> lines,List<string> extra,decimal total,DateTime stamp)
    {
        Fonts();
        var doc=new Document();
        doc.Styles["Normal"]!.Font.Name="CRM";
        doc.Styles["Normal"]!.Font.Size=10;
        string heading=kind switch {"work"=>"Акт выполненных работ","defect"=>"Акт неисправности","receipt"=>"Квитанция приёма","issue"=>"Документ выдачи",_=>"Документ"};
        foreach(string copy in kind=="receipt"?new[]{"Экземпляр клиента","Экземпляр сервиса"}:new[]{""})
        {
            var s=doc.AddSection();
            var title=s.AddParagraph($"{heading} №{number}");
            title.Format.Font.Size=17;
            title.Format.SpaceAfter=12;
            void Line(string line)
            {
                if(line.Length==0) return;
                var p=s.AddParagraph(line.Replace("\r","").Replace("\n"," "));
                p.Format.SpaceAfter=7;
            }
            Line(service); Line(copy);
            Line($"Заказ №{o["id"]}  ·  Версия {revision}  ·  {stamp:dd.MM.yyyy HH:mm} UTC");
            Line($"Клиент: {o["client"]}   {o["company"]}");
            Line($"Адрес: {o["address"]}");
            Line($"Устройство: {o["category"]} {o["brand"]} {o["model"]}. S/N: {o["serial"]}");
            if(kind=="receipt")
            {
                Line($"Неисправность со слов клиента: {o["problem"]}");
                Line($"Состояние: {o["condition"]}");
                Line($"Комплектация: {o["kit"]}");
                Line($"Срок диагностики: {o["diagnosis_due"]:dd.MM.yyyy HH:mm} UTC");
                Line(terms);
            }
            Line(note);
            foreach(var item in extra) Line(item);
            foreach(var line in lines) Line($"{line["name"]}   {line["qty"]:0.###} {line["unit"]} × {line["price"]:0.00} ₽ = {line["amount"]:0.00} ₽");
            if(kind=="work") Line($"Всего: {total:0.00} ₽");
            if(kind!="defect") Line("Сотрудник _____________________     Клиент _____________________");
        }
        var renderer=new PdfDocumentRenderer {Document=doc};
        renderer.RenderDocument();
        using var buffer=new MemoryStream();
        renderer.PdfDocument.Save(buffer,false);
        return buffer.ToArray();
    }
    internal static byte[] Label(Row order)
    {
        Fonts();
        using var doc=new PdfDocument();
        var page=doc.AddPage();
        page.Width=XUnit.FromMillimeter(80);
        page.Height=XUnit.FromMillimeter(55);
        using var g=XGraphics.FromPdfPage(page);
        var font=new XFont("CRM",10);
        string id=order.Get<int>("id").ToString();
        g.DrawString($"Заказ №{id}",new XFont("CRM",15),XBrushes.Black,12,24);
        string model=$"{order["category"]} {order["model"]}";
        g.DrawString(model[..Math.Min(30,model.Length)],font,XBrushes.Black,12,45);
        string sn=order.Get<string>("serial");
        g.DrawString($"S/N {sn[..Math.Min(26,sn.Length)]}",font,XBrushes.Black,12,61);
        var code=new Code128Writer().encode(id,BarcodeFormat.CODE_128,195,52);
        for(int x=0;x<code.Width;x++)
            if(code[x,0]) g.DrawRectangle(XBrushes.Black,14+x,76,1,45);
        g.DrawString(id,font,XBrushes.Black,12,139);
        using var buffer=new MemoryStream();
        doc.Save(buffer,false);
        return buffer.ToArray();
    }
}
