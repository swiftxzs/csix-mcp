using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.IO.Compression;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

internal static class EngineeringReport
{
    internal static void Register(McpServer server,string product) => Register(server, () => product);

    internal static void Register(McpServer server,Func<string> productProvider) => server.AddTool(new McpToolDef
    {
        Name="export_engineering_report", Toolset="reports", ReadOnly=true,
        Description="Export bundled CSI verification examples to HTML, Excel, PDF and JSON with source rows and outcome counts. No live design verdict or combined bridge report.",
        InputSchema=SchemaBuilder.Object(new(){ ["example"]=Str("Exact fixture name, omit for all") }),
        Handler=a=>Task.FromResult<object?>(Export(productProvider(),(string?)a["example"],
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
    static bool IsExcelNumber(string s)
    {
        if (string.IsNullOrEmpty(s) || char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1]) || s[0] == '+') return false;
        // Preserve leading-zero IDs (e.g. "001") as text so Excel never strips zeros.
        if (s.Length > 1 && s[0] == '0' && char.IsDigit(s[1])) return false;
        if (s.Length > 2 && s[0] == '-' && s[1] == '0' && char.IsDigit(s[2])) return false;
        return double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var d) && double.IsFinite(d);
    }

    internal static string Write(string home,string name,string title,List<string[]> rows,object data,bool escapePdf=false,
        Dictionary<string,List<string[]>>? sheets=null,string? embeddedSvg=null)
    {
        string dir=Path.Combine(home,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string FileName(string extension)=>Path.Combine(dir,name+"."+extension);
        File.WriteAllText(FileName("json"),System.Text.Json.JsonSerializer.Serialize(data));
        string Html(string s)=>WebUtility.HtmlEncode(s);
        bool richHtml = sheets is { Count: > 0 } || !string.IsNullOrWhiteSpace(embeddedSvg);
        string CellHtml(string cell) => richHtml && cell is "ok" or "attention" or "failed" or "skipped" or "unsupported"
            ? $"<span class='badge b-{cell}'>{Html(cell)}</span>" : Html(cell);
        var table=rows.Select(row=>"<tr>"+string.Concat(row.Select(x=>"<td>"+CellHtml(x)+"</td>"))+"</tr>");
        string svgBlock = string.IsNullOrWhiteSpace(embeddedSvg) ? "" : $"<section class='diagram'><h2>Model Preview (Global XZ)</h2>{embeddedSvg}</section>";
        File.WriteAllText(FileName("html"),"<!doctype html><meta charset=utf-8><title>"+Html(title)+"</title>"+
            "<style>body{font:14px/1.45 system-ui,-apple-system,sans-serif;color:#143049;margin:24px;background:#f8fafc}"+
            "h1{margin:0 0 12px;font-size:20px}h2{margin:16px 0 8px;font-size:15px;color:#1d4e89}"+
            ".diagram{margin:14px 0 18px;background:#fff;border:1px solid #d7e2ec;border-radius:8px;padding:12px;max-width:960px}"+
            ".diagram svg{width:100%;height:auto;display:block;border-radius:4px}"+
            "table{border-collapse:collapse;background:#fff;border:1px solid #d7e2ec;width:100%;max-width:1200px}"+
            "td{padding:.48em .65em;border-bottom:1px solid #e2e8f0;vertical-align:top}"+
            "tr:nth-child(odd){background:#f1f7fb}tr:first-child{font-weight:700;background:#143049;color:#fff}"+
            ".badge{display:inline-block;padding:1px 7px;border-radius:10px;font-size:12px;font-weight:600}"+
            ".b-ok{background:#d3f9d8;color:#1b4332}.b-attention{background:#fff3bf;color:#7f4f24}"+
            ".b-failed{background:#ffe3e3;color:#9b1c1c}.b-skipped,.b-unsupported{background:#e9ecef;color:#495057}</style>"+
            "<h1>"+Html(title)+"</h1>"+svgBlock+"<table>"+string.Concat(table)+"</table>");
        var workbookSheets = sheets is { Count: > 0 } ? sheets : new Dictionary<string, List<string[]>> { ["Report"] = rows };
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
            var overrides = new StringBuilder();
            var sheetElems = new StringBuilder();
            var wbRels = new StringBuilder();
            int idx = 0;
            foreach (var (sheetName, sheetRows) in workbookSheets)
            {
                idx++;
                string cleanName = new string(sheetName.Where(c => c is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')).Take(31).ToArray());
                if (string.IsNullOrWhiteSpace(cleanName)) cleanName = $"Sheet{idx}";
                overrides.Append($"<Override PartName='/xl/worksheets/sheet{idx}.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/>");
                sheetElems.Append($"<sheet name='{Html(cleanName)}' sheetId='{idx}' r:id='rId{idx}'/>");
                wbRels.Append($"<Relationship Id='rId{idx}' Type='{rel}/worksheet' Target='worksheets/sheet{idx}.xml'/>");
                var cells = sheetRows.Select(row => "<row>" + string.Concat(row.Select(x =>
                    IsExcelNumber(x) ? $"<c t='n'><v>{x}</v></c>" : "<c t='inlineStr'><is><t>" + Html(x) + "</t></is></c>")) + "</row>");
                Add($"xl/worksheets/sheet{idx}.xml", $"<worksheet xmlns='{ns}'><cols><col min='1' max='13' width='22' customWidth='1'/></cols><sheetData>" + string.Concat(cells) + "</sheetData></worksheet>");
            }
            Add("[Content_Types].xml",$"<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/>{overrides}</Types>");
            Add("_rels/.rels",Relationship("officeDocument","xl/workbook.xml"));
            Add("xl/workbook.xml",$"<workbook xmlns='{ns}' xmlns:r='{rel}'><sheets>{sheetElems}</sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels",$"<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>{wbRels}</Relationships>");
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
