using System;
using System.IO;
using System.Xml;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PDFXEdit;

namespace AIAnnotation
{
    // The visible label and the measurement value share /Contents.
    internal static class Label
    {
        static readonly Regex Value =
            new Regex(@"^\s*[+-]?(?:\d[\d,]*(?:\.\d+)?|\.\d+)\s*(?:mm|cm|km|m|in|ft|yd)(?:[23²³]|\^[23])?\s*$",
                      RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal static string Merge(string source, string label)
        {
            label = (label ?? "").Trim();
            if (label.Length == 0 || label.Length > 4096 || Regex.IsMatch(label, @"[\x00\r\n\u2028\u2029]") ||
                Value.IsMatch(label))
                throw new IOException("请填写一行有效标签，最多 4096 字。");
            string[] lines = Regex.Split(source ?? "", @"\r\n?|\n");
            int number = -1, labels = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                if (String.IsNullOrWhiteSpace(lines[i]))
                    continue;
                if (number >= 0)
                    throw new IOException("测量值不唯一或后面有备注，未修改。");
                if (Value.IsMatch(lines[i]))
                    number = i;
                else if (++labels > 1)
                    throw new IOException("多行说明请手动处理。");
            }
            if (number < 0)
                throw new IOException("找不到带单位的测量数值，未修改。");
            string sep = source.Contains("\r\n") ? "\r\n" : source.Contains("\r") ? "\r" : "\n";
            return label + sep + String.Join(sep, lines, number, lines.Length - number);
        }
        internal static void Check(IPXV_Document doc, IPXC_Annotation a)
        {
            if (doc.DelayedClose || doc.ActiveTextEditor != null)
                throw new IOException("请先结束编辑并重新选中一条测量标注。");
            var source = doc.CoreDoc.SrcInfo;
            var path = source == null ? null : source.ActualFileName;
            if (!String.IsNullOrEmpty(path) && File.Exists(path) &&
                (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
                throw new IOException("PDF 文件只读，未修改。");
            if (a == null || a.IndexOnPage < 0 || (a.Flags & (1 | 2 | 32 | 64 | 128)) != 0 ||
                doc.CoreDoc.RequestPermission(PXC_RequestObj.Perm_ObjAnnot, PXC_RequestOper.Perm_OperModify,
                                              IntPtr.Zero) != PXC_PermStatus.Perm_ReqGranted)
                throw new IOException("标注已锁定、不可见或文档不允许修改。");
            var m = a.Data as IPXC_AnnotData_Markup;
            if (m == null ||
                !(m is IPXC_AnnotData_Line && m.Intent == "LineDimension" ||
                  m is IPXC_AnnotData_Poly && (m.Intent == "PolygonDimension" || m.Intent == "PolyLineDimension")))
                throw new IOException("只支持距离、周长和面积测量标注。");
        }
        internal static string RewriteRich(string xml, string original, string label)
        {
            if (String.IsNullOrWhiteSpace(xml))
                return xml;
            var doc = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
            using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
            })) doc.Load(reader);
            var ps = doc.SelectNodes("//*[local-name()='p']");
            if (ps.Count < 1 || ps.Count > 2 || !Value.IsMatch(ps[ps.Count - 1].InnerText))
                throw new IOException("复杂富文本，请手动修改。");
            XmlNode row = ps[0];
            if (ps.Count == 1)
            {
                if (!Value.IsMatch(original.Trim()))
                    throw new IOException("富文本和标签不一致。");
                row = row.ParentNode.InsertBefore(row.CloneNode(true), row);
            }
            else if (!original.TrimStart().StartsWith(row.InnerText.Trim(), StringComparison.Ordinal))
                throw new IOException("富文本和标签不一致。");
            var nodes = row.SelectNodes(".//text()");
            if (nodes.Count == 0)
                row.InnerText = label;
            else
                for (int i = 0; i < nodes.Count; i++)
                    nodes[i].Value = i == 0 ? label : "";
            return doc.OuterXml;
        }
        internal static void Fill(IPXV_Document doc, uint expected, string text)
        {
            if (doc == null || doc.ID != expected || doc.DelayedClose)
                throw new IOException("当前文档已变化，请回到原图纸。");
            var sel = doc.ActiveSel as IPXV_AnnotSelection;
            if (sel == null || sel.Items.Count != 1)
                throw new IOException("请在当前 PDF 中只选中一条测量标注。");
            var annot = sel.Items[0];
            Check(doc, annot);
            string before = annot.Data.Contents, after = Merge(before, text);
            if (before == after)
                return;
            var change = new LabelChange(doc, annot, before, after);
            change.Redo(0);
            try
            {
                doc.OperationHistory.AddNew(change, 0);
            }
            catch
            {
                change.Undo(0);
                throw;
            }
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class LabelChange : IOperationHistoryItem
    {
        readonly IPXV_Document doc;
        readonly IPXC_Annotation mark;
        readonly string before, after, oldRich, newRich;
        internal LabelChange(IPXV_Document d, IPXC_Annotation a, string oldValue, string newValue)
        {
            doc = d;
            mark = a;
            before = oldValue;
            after = newValue;
            oldRich = ((IPXC_AnnotData_Markup)a.Data).RichContent;
            newRich = Label.RewriteRich(oldRich, oldValue, newValue.Split('\r', '\n')[0]);
        }
        public string Title
        {
            get {
                return "AI 填入测量标签";
            }
        }
        public string UndoTitle
        {
            get {
                return Title;
            }
        }
        public string RedoTitle
        {
            get {
                return Title;
            }
        }
        public ulong UsedMemSize
        {
            get {
                return (ulong)(512 + 2 * (before.Length + after.Length));
            }
        }
        public void OnNewUILang() {}
        public void MergeWith(IOperationHistoryItem other)
        {
            throw new COMException("Separate edits", unchecked((int)0x80004001));
        }
        public void Undo(int flags) { Apply(after, before); }
        public void Redo(int flags) { Apply(before, after); }
        static string Normal(string s) { return (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n'); }
        void Set(string text)
        {
            var data = (IPXC_AnnotData_Markup)mark.Data;
            var rich = text == before ? oldRich : newRich;
            if (!String.IsNullOrEmpty(rich))
                data.RichContent = rich;
            data.Contents = text;
            mark.Data = data;
            doc.FireAnnotChangedEvent(mark);
            doc.Modified = true;
            doc.InvalidateAnnot(mark, 0, null);
#if HOSTTEST
            Plugin.Log("read " + mark.Data.Contents.Replace("\n", "_n").Replace("\r", "_r") + " orig " +
                       text.Replace("\n", "_n").Replace("\r", "_r"));
#endif
            if (Normal(mark.Data.Contents) != Normal(text))
                throw new IOException("标签读回不一致。");
            if (!String.IsNullOrEmpty(rich) && ((IPXC_AnnotData_Markup)mark.Data).RichContent != rich)
                throw new IOException("富文本标签读回不一致。");
        }
        void Apply(string expected, string text)
        {
            Label.Check(doc, mark);
            if (Normal(mark.Data.Contents) != Normal(expected))
                throw new IOException("该标注已被其他操作修改。");
            uint flags = mark.Flags;
            try
            {
                if ((flags & 512) != 0)
                    mark.Flags = flags & ~512U;
                try
                {
                    Set(text);
                }
                catch (Exception problem)
                {
                    Plugin.Log("write failed " + problem.Message);
                    try
                    {
                        Set(expected);
                    }
                    catch
                    {
                        throw new IOException("恢复失败，请检查该标注，不要保存未确认的修改。");
                    }
                    throw;
                }
            }
            finally
            {
                if (mark.Flags != flags)
                    mark.Flags = flags;
            }
        }
    }
}
