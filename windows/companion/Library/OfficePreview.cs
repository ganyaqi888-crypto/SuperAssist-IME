using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace SuperAssist;

// Read selected text nodes only. No automation, macro execution, relationship
// resolution, external links or extraction of archive paths to the file system.
internal static class OfficePreview
{
    private const int MaxText=32000, MaxXml=8<<20;
    internal static string Read(string path,string filename,CancellationToken ct)
    {
        var ext=Path.GetExtension(filename).ToLowerInvariant();
        using var input=File.OpenRead(path);
        if(ext is ".txt" or ".csv")
        {
            using var reader=new StreamReader(input,Encoding.UTF8,true);
            char[] chars=new char[MaxText];
            return new string(chars,0,reader.ReadBlock(chars,0,chars.Length));
        }
        if(ext is not (".docx" or ".xlsx" or ".pptx"))throw new InvalidDataException("文字预览支持 DOCX、XLSX、PPTX、TXT 和 CSV。");
        if(input.Length>32<<20)throw new InvalidDataException("超过 32 MB 的文档请另存后查看。");
        using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        if(zip.Entries.Count>4096)throw new InvalidDataException("文档内文件过多。");
        var output=new StringBuilder();
        var strings=new List<string>();
        var budget=MaxXml;
        if(ext==".docx")Parse("word/document.xml");
        if(ext==".xlsx")Parse("xl/sharedStrings.xml",true);
        if(ext is ".xlsx" or ".pptx")
        {
            for(int i=1;i<=40&&output.Length<MaxText;i++)
            {
                ct.ThrowIfCancellationRequested();
                string name=ext==".xlsx"?$"xl/worksheets/sheet{i}.xml":$"ppt/slides/slide{i}.xml";
                if(zip.GetEntry(name)==null)continue;
                output.AppendLine(ext==".xlsx"?$"工作表 {i}":$"幻灯片 {i}");
                Parse(name);
                output.AppendLine();
            }
        }
        if(output.Length==0)throw new InvalidDataException("未找到可预览的正文。");
        return output.ToString(0,Math.Min(output.Length,MaxText));

        void Parse(string name,bool shared=false)
        {
            var entry=zip.GetEntry(name);
            if(entry==null)return;
            if(entry.Length>budget)throw new InvalidDataException("文档展开后超过 8 MB。");
            var settings=new XmlReaderSettings{XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=Math.Max(1,entry.Length)};
            budget-=(int)entry.Length;
            using var stream=entry.Open();
            using var xml=XmlReader.Create(stream,settings);
            var word=new StringBuilder();
            bool lookup=false;
            string node="";
            while(output.Length<MaxText&&xml.Read())
            {
                ct.ThrowIfCancellationRequested();
                if(xml.Depth>96)throw new InvalidDataException("文档结构过深。");
                if(xml.NodeType==XmlNodeType.Element)
                {
                    if(xml.LocalName=="si")word.Clear();
                    if(xml.LocalName=="c")lookup=xml.GetAttribute("t")=="s";
                    node=xml.LocalName;
                }
                else if(xml.NodeType==XmlNodeType.EndElement)
                {
                    node="";
                    if(xml.LocalName=="si"&&shared)
                    {
                        if(strings.Count>=100000)throw new InvalidDataException("共享字符串过多。");
                        strings.Add(word.ToString());
                    }
                    if(xml.LocalName is "p" or "row")output.AppendLine();
                    if(xml.LocalName=="c")output.Append('\t');
                }
                else if(xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA&&node is "t" or "v")
                {
                    string value=xml.Value;
                    if(shared)word.Append(value);
                    else
                    {
                        if(node=="v"&&lookup)value=int.TryParse(value,out int n)&&n>=0&&n<strings.Count?strings[n]:"";
                        output.Append(value,0,Math.Min(MaxText-output.Length,value.Length));
                    }
                }
            }
        }
    }
}
