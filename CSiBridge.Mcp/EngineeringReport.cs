using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.IO.Compression;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static class EngineeringReport
{
    internal static void Register(McpServer server,string product) => server.AddTool(new McpToolDef
    {
        Name="export_engineering_report", Toolset="reports", ReadOnly=true,
        Description="Export bundled CSI verification examples to HTML, Excel, PDF and JSON with source rows and outcome counts. No live design verdict or combined bridge report.",
        InputSchema=SchemaBuilder.Object(new(){ ["example"]=Str("Exact fixture name, omit for all") }),
        Handler=a=>Task.FromResult<object?>(Export(product,(string?)a["example"],
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"csix","verification")))
    });

    internal static string Export(string product,string? example,string home)
    {
        var assembly=typeof(EngineeringReport).Assembly;
        List<string[]> rows=[];
        var outcomes=new Dictionary<string,int>();
        int examples=0;
        string[] fields=["Case","Object","Station","Field","Units","Expected","Actual","Error","AbsoluteTolerance","RelativeTolerance","Outcome","Page"];
        rows.Add(["CSI verification examples",product,"Filter",example??"All"]);
        rows.Add(["Limited to listed checks. Derived values provisional. Combined bridge reporting withheld."]);
        foreach(var key in assembly.GetManifestResourceNames().Where(k=>k.StartsWith("verification/")).Order())
        {
            using var stream=assembly.GetManifestResourceStream(key)!;
            var doc=JsonNode.Parse(stream)!;
            if ((string?)doc["product"]!=product || example!=null && (string?)doc["example"]!=example) continue;
            if ((int?)doc["schema_version"]!=1) throw new InvalidDataException("Unexpected comparison schema");
            string Get(string name)=>doc[name]!.ToString();
            rows.Add([Get("example"),"Build",Get("build"),"Revision",Get("revision"),Get("manual")]);
            examples++;
            rows.Add(["Fixture",Get("fixture"),"Result units",Get("result_units")]);
            rows.Add(["Source",key.Replace((char)92,'/')]);
            rows.Add(["Model SHA256",Get("model_sha256")]);
            rows.Add(["Manual SHA256",Get("document_sha256")]);
            rows.Add([Get("precision"),Get("solver")]);
            rows.Add(["Check",..fields]);
            int index=0;
            foreach(var check in doc["checks"]!.AsArray())
            {
                string outcome=(string?)check!["Outcome"]??"unknown";
                outcomes[outcome]=outcomes.GetValueOrDefault(outcome)+1;
                rows.Add([(++index).ToString(),..fields.Select(f=>check[f]?.ToString()??"-")]);
            }
        }
        if(rows.Count==2) throw new ArgumentException("No bundled example for this product and filter");
        rows.Insert(1,["Examples",examples.ToString(),"Checks",outcomes.Values.Sum().ToString(),
            ..outcomes.OrderBy(p=>p.Key).Select(p=>$"{p.Key} = {p.Value}")]);
        return ReportFiles.Write(home,"verification","CSI verification",rows,new {
            schema_version=1,product,example,examples,outcomes,rows
        });
    }
}

internal static class ReportFiles
{
    internal static string Write(string home,string name,string title,List<string[]> rows,object data,bool escapePdf=false)
    {
        string dir=Path.Combine(home,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string FileName(string extension)=>Path.Combine(dir,name+"."+extension);
        File.WriteAllText(FileName("json"),System.Text.Json.JsonSerializer.Serialize(data));
        string Html(string s)=>WebUtility.HtmlEncode(s);
        var table=rows.Select(row=>"<tr>"+string.Concat(row.Select(x=>"<td>"+Html(x)+"</td>"))+"</tr>");
        File.WriteAllText(FileName("html"),"<!doctype html><meta charset=utf-8><title>"+Html(title)+"</title>"+
            "<style>body{font:14px system-ui;color:#143049}table{border-collapse:collapse}td{padding:.5em;border-bottom:1px solid #ccd}tr:nth-child(odd){background:#edf5fa}tr:first-child{font-weight:bold}</style><table>"+
            string.Concat(table)+"</table>");
        using(var zip=ZipFile.Open(FileName("xlsx"),ZipArchiveMode.Create))
        {
            void Add(string part,string xml)
            {
                using var writer=new StreamWriter(zip.CreateEntry(part).Open());
                writer.Write(xml);
            }
            const string ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            const string rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            string Relationship(string type,string target)=>$"<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='rId1' Type='{rel}/{type}' Target='{target}'/></Relationships>";
            Add("[Content_Types].xml","<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/><Override PartName='/xl/worksheets/sheet1.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/></Types>");
            Add("_rels/.rels",Relationship("officeDocument","xl/workbook.xml"));
            Add("xl/workbook.xml",$"<workbook xmlns='{ns}' xmlns:r='{rel}'><sheets><sheet name='Report' sheetId='1' r:id='rId1'/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels",Relationship("worksheet","worksheets/sheet1.xml"));
            var cells=rows.Select(row=>"<row>"+string.Concat(row.Select(x=>"<c t='inlineStr'><is><t>"+Html(x)+"</t></is></c>"))+"</row>");
            Add("xl/worksheets/sheet1.xml",$"<worksheet xmlns='{ns}'><cols><col min='1' max='13' width='26' customWidth='1'/></cols><sheetData>"+string.Concat(cells)+"</sheetData></worksheet>");
        }
        Pdf(FileName("pdf"),escapePdf ? rows.Select(r=>r.Select(Ascii).ToArray()).ToList() : rows);
        return dir;
    }

    // The built-in PDF font covers ASCII. Show other characters as visible code points.
    internal static string Ascii(string s)=>string.Concat(s.Select(c=>c is >=' ' and <='~' ? c.ToString() : $"\\u{(int)c:X4}"));

    // Fixed-width text for the bundled ASCII fixtures. Fail instead of silently replacing symbols.
    static void Pdf(string path,List<string[]> rows)
    {
        var lines=rows.Select(r=>string.Join(" | ",r)).ToList();
        if(lines.Any(l=>l.Any(c=>c<' ' || c>'~'))) throw new InvalidDataException("Unsupported PDF character");
        var pages=lines.SelectMany(l=>l.Chunk(152).Select(x=>new string(x))).Chunk(43).ToList();
        List<string> objects=["<< /Type /Catalog /Pages 2 0 R >>","", "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>"];
        List<string> kids=[];
        foreach(var page in pages)
        {
            int number=objects.Count+1;
            kids.Add($"{number} 0 R");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /Font << /F1 3 0 R >> >> /Contents {number+1} 0 R >>");
            string Escape(string x)=>x.Replace("\\","\\\\").Replace("(","\\(").Replace(")","\\)");
            string body="BT /F1 8 Tf 30 563 Td 12 TL\n"+string.Concat(page.Select(x=>"("+Escape(x)+") Tj T*\n"))+"ET\n";
            objects.Add($"<< /Length {body.Length} >>\nstream\n{body}endstream");
        }
        objects[1]=$"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(" ",kids)}] >>";
        var pdf=new StringBuilder("%PDF-1.4\n");
        var offsets=new List<int>();
        foreach(string item in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{item}\nendobj\n");
        }
        int start=pdf.Length;
        pdf.Append($"xref\n0 {objects.Count+1}\n0000000000 65535 f \n");
        foreach(int offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count+1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        File.WriteAllText(path,pdf.ToString(),Encoding.ASCII);
    }
}
