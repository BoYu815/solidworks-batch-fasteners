using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed class LibraryFamily
    {
        internal readonly string Key, Name, Standard, Table, LengthTable, Template;
        internal LibraryFamily(string key, string name, string standard, string table, string lengthTable, string template)
        {
            Key = key; Name = name; Standard = standard; Table = table; LengthTable = lengthTable; Template = template;
        }
        public override string ToString() { return Name + " · " + Standard; }
        internal string Category { get { return Name.EndsWith("螺栓") ? "螺栓" : Name.EndsWith("螺钉") ? "螺钉" : Name.EndsWith("螺母") ? "螺母" : "垫圈"; } }
    }

    internal sealed class LibraryVariant
    {
        internal LibraryFamily Family;
        internal string Size, Template;
        internal double Length;
        internal Dictionary<string, string> Data;
        internal double ThreadLength;
        internal string Configuration { get { return Size + (Length == 0 ? "" : "x" + Length.ToString("0.###", CultureInfo.InvariantCulture)); } }
        internal string Identity { get { return Family.Key + "-" + Configuration; } }
        internal string DisplaySize { get { return Configuration.Replace("x", " × "); } }
        internal double Nominal { get { return Double.Parse(Size.TrimStart('M', 'm'), CultureInfo.InvariantCulture); } }
        internal double Pitch { get { return Data.ContainsKey("pitch") ? Number("pitch") : 0; } }
        internal double Number(string name) { return Double.Parse(Data[name], CultureInfo.InvariantCulture); }
        internal Dictionary<string, double> Dimensions()
        {
            var result = new Dictionary<string, double>();
            switch (Family.Key)
            {
                case "GB5781":
                    result.Add("d@Sketch5", Number("Nominal_Diameter"));
                    result.Add("s@Sketch2", Number("Head_Diameter_Inscribed"));
                    result.Add("k@BaseHead", Number("Head_Thickness"));
                    result.Add("l@BaseBody", Length);
                    result.Add("dw@Sketch3", Number("Diameter2"));
                    result.Add("c@Sketch3", Number("flange_thickness"));
                    result.Add("r@HeadFillet", Number("Radius"));
                    result.Add("D2@Sketch4", Number("Head_Diameter_Inscribed"));
                    break;
                case "GB41":
                    result.Add("D@Sketch1", Number("Nominal_Diameter"));
                    result.Add("s@Sketch1", Number("Short_Diameter"));
                    result.Add("m@BaseNut", Number("THICK_M"));
                    result.Add("dw@Sketch2", Number("Short_Diameter") - .75);
                    result.Add("D2@Sketch2", Number("THICK_M") / 2);
                    break;
                case "GB70.1":
                    result.Add("d@Sketch2", Number("Diameter"));
                    result.Add("dk@Sketch1", Number("Head_Diameter"));
                    result.Add("k@BaseHead", Number("Head_Thickness"));
                    result.Add("l@BaseBody", Length);
                    result.Add("s@Sketch3", Number("Head_Diameter_Inscribed"));
                    result.Add("t@HexagonSocket", Number("Slot_Depth"));
                    result.Add("r@HeadFillet", Number("Radius"));
                    result.Add("D1@Chamfer1", Number("Radius"));
                    break;
                case "GB95":
                case "GB97.1":
                case "GB96":
                case "GB848":
                case "GB5287":
                    result.Add("d1@Sketch1", Number("Insid_dia"));
                    result.Add("d2@Sketch1", Number("Outside_Diameter"));
                    result.Add("h@Base-Extrude", Number("Thickness"));
                    break;
                case "GB93":
                    result.Add("d@Sketch1", Number("Insid_dia"));
                    result.Add("b@Sketch1", Number("Width"));
                    result.Add("S@Base-Extrude", Number("Thickness"));
                    result.Add("m@Sketch2", Number("Slot_Width"));
                    break;
                case "GB6170":
                case "GB6172.1":
                    result.Add("D@Sketch1", Nominal);
                    result.Add("s@Sketch1", Number("Inside_Diameter"));
                    result.Add("m@BaseNut", Number("Nut_Height"));
                    if (Family.Key == "GB6170") result.Add("D1@EndChamfer", Number("Diameter2"));
                    break;
                case "GB70.3":
                    result.Add("d@Sketch1", Nominal);
                    result.Add("l@Sketch1", Length);
                    result.Add("dk@Sketch4", Number("Head_Diameter"));
                    result.Add("k@Sketch1", Number("Head_Thickness"));
                    result.Add("s@Sketch2", Number("Head_Diameter_Inscribed"));
                    result.Add("t@HexagonSocket", Number("Slot_Depth"));
                    result.Add("r@HeadFillet", Number("Radius"));
                    break;
                case "GB70.2":
                    result.Add("d@Sketch2", Nominal);
                    result.Add("l@BaseBody", Length);
                    result.Add("dk@Sketch1", Number("Head_Diameter"));
                    result.Add("k@BaseHead", Number("Head_Thickness"));
                    result.Add("r@HeadFillet", Number("Radius"));
                    result.Add("e@Sketch3", Number("Diameter2"));
                    result.Add("s@Sketch4", Number("Hex_Key_Size"));
                    result.Add("t@HexagonSocket", Number("Hex_Key_Depth"));
                    result.Add("a@Sketch1", Number("hex_drill_diameter"));
                    break;
                case "GB818":
                    result.Add("d@Sketch1", Nominal);
                    result.Add("l@Sketch1", Length);
                    result.Add("a@Sketch1", Number("Thread_Setback_Under_Head"));
                    result.Add("da@Sketch1", Number("Diameter2"));
                    result.Add("dk@Sketch1", Number("Head_Diameter"));
                    result.Add("k@Sketch1", Number("Head_Thickness"));
                    result.Add("r1@Sketch1", Number("Radius1"));
                    result.Add("m@Sketch6", Number("Cross_Slot_Width"));
                    break;
            }
            return result;
        }
    }

    internal sealed class ToolboxCatalog
    {
        private static readonly LibraryFamily[] Definitions = {
            new LibraryFamily("GB5781", "全螺纹六角头螺栓", "GB/T 5781", "BOLT_HHBFTC", "BOLT_HHBFTC_LD",
                @"bolts and studs\hexagon head bolts\hex head bolts-full thread grade c gb.sldprt"),
            new LibraryFamily("GB41", "C 级六角螺母", "GB/T 41", "NUT_SNC1", null,
                @"nuts\hexagon nuts\hexagon nuts grade c gb.sldprt"),
            new LibraryFamily("GB70.1", "内六角圆柱头螺钉", "GB/T 70.1", "SCREWS_HSHCS", "SCREWS_HSHCS_LENGTH",
                @"screws\socket head screws\hexagon socket head cap screws gb.sldprt"),
            new LibraryFamily("GB95", "平垫圈", "GB/T 95", "WASHER_SMWC", null,
                @"washers and rings\plain washer\plain washers--product grade c gb.sldprt"),
            new LibraryFamily("GB93", "标准型弹簧垫圈", "GB/T 93", "WASHER_SW", null,
                @"washers and rings\spring lock washers\spring lock washers--normal type gb.sldprt"),
            new LibraryFamily("GB70.3", "内六角沉头螺钉", "GB/T 70.3", "SCREWS_HSCHS", "SCREWS_HSCHS_LENGTH",
                @"Screws\Socket head screws\Hexagon socket countersunk head screws GB.SLDPRT"),
            new LibraryFamily("GB70.2", "内六角圆头螺钉", "GB/T 70.2", "GB_DATA_Socket_TYPE7", "GB_DATA_Socket_TYPE7_1",
                @"Screws\Socket head screws\Hexagon socket button head screws GB.SLDPRT"),
            new LibraryFamily("GB818", "十字槽盘头螺钉", "GB/T 818", "GB_DATA_Cross_screws_TYPE1", "GB_DATA_Cross_screws_TYPE1_1",
                @"Screws\Machine screws\Cross recessed pan head screws GB.SLDPRT"),
            new LibraryFamily("GB6170", "1 型六角螺母", "GB/T 6170", "NUT_SNAB1", null,
                @"Nuts\Hexagon nuts\Hex nuts, style 1-Grades AB GB.SLDPRT"),
            new LibraryFamily("GB6172.1", "六角薄螺母", "GB/T 6172.1", "NUT_STNAB", null,
                @"Nuts\Hexagon nuts\Hex thin nuts-Grades AB-Chamfered GB.SLDPRT"),
            new LibraryFamily("GB97.1", "标准系列平垫圈", "GB/T 97.1", "WASHER_PWNA", null,
                @"Washers and Rings\Plain Washer\Plain washers-N series-Grade A GB.SLDPRT"),
            new LibraryFamily("GB96", "大系列平垫圈", "GB/T 96", "WASHER_PWLAC", null,
                @"Washers and Rings\Plain Washer\Plain washers-L series-Grades AC GB.SLDPRT"),
            new LibraryFamily("GB848", "小系列平垫圈", "GB/T 848", "WASHER_PWSA", null,
                @"Washers and Rings\Plain Washer\Plain washers-S series-Grade A GB.SLDPRT"),
            new LibraryFamily("GB5287", "特大系列平垫圈", "GB/T 5287", "WASHER_PWEC", null,
                @"Washers and Rings\Plain Washer\Plain washers-XL series-Grade C GB.SLDPRT")
        };
        internal readonly List<LibraryVariant> Variants = new List<LibraryVariant>();
        private readonly List<Dictionary<string, string>> clearances;
        private readonly List<Dictionary<string, string>> threads;
        internal readonly string DatabasePath, TemplatePath;

        internal ToolboxCatalog(ISldWorks app) : this(app, null) { }

        internal ToolboxCatalog(ISldWorks app, string selectedRoot)
            : this(app.GetExecutablePath(), app.GetUserPreferenceStringValue(52), selectedRoot) { }

        internal ToolboxCatalog(string executable, string preference, string selectedRoot)
        {
            string install = Directory.Exists(executable) ? executable : Path.GetDirectoryName(executable);
            var roots = new[] { selectedRoot, preference, install }
                .Where(s => !String.IsNullOrWhiteSpace(s) && Directory.Exists(s)).SelectMany(Ancestors)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            TemplatePath = roots.Select(p => Path.Combine(p, "browser", "GB"))
                .FirstOrDefault(p => Definitions.Any(f => File.Exists(Path.Combine(p, f.Template))));
            DatabasePath = roots.SelectMany(p => new[] { Path.Combine(p, "swbrowser.sldedb"),
                Path.Combine(p, "lang", "english", "swbrowser.sldedb"), Path.Combine(p, "lang", "chinese-simplified", "swbrowser.sldedb"),
                Path.Combine(p, "Toolbox", "data utilities", "lang", "English", "swbrowser.sldedb") }).FirstOrDefault(File.Exists);
            if (TemplatePath == null || DatabasePath == null)
                throw new InvalidOperationException("找不到本机 Toolbox 国标模板或规格库。请在「系统选项 → 异型孔向导/Toolbox」核对库目录。");
            using (var db = new ReadOnlySpecificationDb(DatabasePath))
            {
                clearances = db.Read("GB_DATA_HW_ScrewClearances");
                threads = db.Read("GB_DATA_THRD");
                foreach (var family in Definitions)
                {
                    string template = Path.Combine(TemplatePath, family.Template);
                    if (!File.Exists(template)) continue;
                    var sizes = db.Read(family.Table).GroupBy(r => r["SIZE"].Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.First());
                    var lengths = family.LengthTable == null ? null : db.Read(family.LengthTable).ToLookup(l => l["SIZE"].Trim(), StringComparer.OrdinalIgnoreCase);
                    foreach (var row in sizes)
                    {
                        var size = row["SIZE"].Trim();
                        double mm;
                        if (!Double.TryParse(size.TrimStart('M', 'm'), NumberStyles.Float, CultureInfo.InvariantCulture, out mm) || mm <= 0) continue;
                        var choices = lengths == null ? new[] { 0.0 } : lengths[size]
                            .Select(l => Double.Parse(l["Length"], CultureInfo.InvariantCulture)).Where(v => v > 0).Distinct().OrderBy(v => v).ToArray();
                        foreach (var length in choices)
                        {
                            var source = lengths == null ? null : lengths[size].First(l => ReadNumber(l, "Length") == length);
                            double threadLength = source != null && source.ContainsKey("Thread_Length") ? ReadNumber(source, "Thread_Length") : double.NaN;
                            Variants.Add(new LibraryVariant { Family = family, Size = size, Template = template, Length = length, Data = row, ThreadLength = threadLength });
                        }
                    }
                }
            }
            if (Variants.Count == 0) throw new InvalidOperationException("Toolbox 库中没有读取到可用规格。");
        }

        private static IEnumerable<string> Ancestors(string root)
        {
            for (var folder = new DirectoryInfo(root); folder != null; folder = folder.Parent)
                yield return folder.FullName;
        }

        internal double[] ClearanceNominals(double diameter)
        {
            return clearances.Where(row => new[] { "Close_Fit", "Normal_Fit", "Loose_Fit" }
                .Any(key => Math.Abs(ReadNumber(row, key) - diameter) <= 0.06))
                .Select(row => ReadNumber(row, "Diameter")).Where(n => n > 0 && n < diameter)
                .Distinct().OrderByDescending(n => n).ToArray();
        }

        internal double[] ThreadPitches(string designation)
        {
            return threads.Where(row => String.Equals(row["full_size"], designation, StringComparison.OrdinalIgnoreCase))
                .Select(row => ReadNumber(row, "TPU")).Where(p => p > 0).Distinct().ToArray();
        }

        private static double ReadNumber(Dictionary<string, string> row, string key)
        {
            double value;
            return Double.TryParse(row[key], NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : Double.NaN;
        }

        private sealed class ReadOnlySpecificationDb : IDisposable
        {
            private IntPtr db;
            private static readonly Encoding Utf8 = new UTF8Encoding(false);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_close(IntPtr db);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_step(IntPtr statement);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_finalize(IntPtr statement);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_column_count(IntPtr statement);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern IntPtr sqlite3_column_name(IntPtr statement, int index);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern IntPtr sqlite3_column_text(IntPtr statement, int index);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
            private static extern int sqlite3_column_bytes(IntPtr statement, int index);

            internal ReadOnlySpecificationDb(string path)
            {
                int status = sqlite3_open_v2(Utf8.GetBytes(path + "\0"), out db, 1, IntPtr.Zero);
                if (status == 0) return;
                Dispose();
                throw new InvalidOperationException("读取 Toolbox 规格库失败，SQLite 返回 " + status);
            }

            internal List<Dictionary<string, string>> Read(string table)
            {
                // Table suffixes come from Definitions, not UI input.
                string sql = "SELECT * FROM " + (table.StartsWith("GB_", StringComparison.Ordinal) ? table : "GB_DATA_Fastener_" + table)
                    + " WHERE CAST(enabled AS INTEGER) = 1";
                IntPtr query;
                int status = sqlite3_prepare_v2(db, Utf8.GetBytes(sql + "\0"), -1, out query, IntPtr.Zero);
                if (status != 0) throw new InvalidOperationException("无法读取 Toolbox 表 " + table + "，SQLite 返回 " + status);
                var result = new List<Dictionary<string, string>>();
                try
                {
                    var columns = Enumerable.Range(0, sqlite3_column_count(query)).Select(i => Marshal.PtrToStringAnsi(sqlite3_column_name(query, i))).ToArray();
                    while ((status = sqlite3_step(query)) == 100)
                    {
                        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < columns.Length; i++)
                        {
                            var ptr = sqlite3_column_text(query, i);
                            int count = sqlite3_column_bytes(query, i);
                            var value = new byte[count];
                            if (ptr != IntPtr.Zero && count > 0) Marshal.Copy(ptr, value, 0, count);
                            row.Add(columns[i], Utf8.GetString(value));
                        }
                        result.Add(row);
                    }
                    if (status != 101) throw new InvalidOperationException("Toolbox 规格表读取中断：" + table);
                    return result;
                }
                finally { sqlite3_finalize(query); }
            }

            public void Dispose()
            {
                if (db != IntPtr.Zero) sqlite3_close(db);
                db = IntPtr.Zero;
            }
        }
    }
}
