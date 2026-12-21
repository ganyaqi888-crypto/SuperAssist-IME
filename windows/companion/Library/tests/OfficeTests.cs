using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Xml;
using SuperAssist;

internal static class OfficeTests
{
    internal static void Test(string temp)
    {
        string file=Path.Combine(temp,"office-sample");
        string Preview(string ext)=>OfficePreview.Read(file,"test."+ext,CancellationToken.None);
        void Package(params (string path,string xml)[] content)
        {
            using var fs=File.Create(file);
            using var archive=new ZipArchive(fs,ZipArchiveMode.Create);
            foreach(var (path,xml) in content)
            {
                using var writer=new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(xml);
            }
        }
        Package(("word/document.xml","<p><t>话术</t></p>"),
                ("xl/sharedStrings.xml","<sst><si><t>报价</t></si></sst>"),
                ("xl/worksheets/sheet1.xml","<row><c t=\"s\"><v>0</v></c><c><f>HIDDEN</f><v>999</v></c></row>"),
                ("ppt/slides/slide1.xml","<p><t>演示</t></p>"),("../x","invalid"));
        if(!Preview("docx").Contains("话术")||!Preview("xlsx").Contains("报价\t999")||Preview("xlsx").Contains("HIDDEN")||
            !Preview("pptx").Contains("演示"))throw new Exception("Office preview incorrect.");
        Package(("word/document.xml","<!DOCTYPE x><p/>"));
        try{Preview("docx");throw new Exception("DTD accepted");}catch(XmlException){}
        Package(("word/document.xml",new string(' ',(8<<20)+1)));
        try{Preview("docx");throw new Exception("Oversize XML accepted");}catch(InvalidDataException){}
        Console.WriteLine("PASS DOCX/XLSX/PPTX text and rejection of oversized XML and DTD.");
    }
}
