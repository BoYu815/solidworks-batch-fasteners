using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed partial class FastenerWindow
    {
        private readonly ComboBox categoryBox = Picker(90);
        private readonly TextBox searchBox = new TextBox { Width = 220 };
        private readonly ComboBox familyBox = Picker(260);
        private readonly ComboBox sizeBox = Picker(78);
        private readonly ComboBox lengthBox = Picker(90);
        private readonly ComboBox choiceBox = Picker(273);
        private readonly NumericUpDown engagementBox = new NumericUpDown { Width = 65, DecimalPlaces = 1, Minimum = 0, Increment = .5M };
        private readonly NumericUpDown quantityBox = new NumericUpDown { Width = 52, Minimum = 1, Maximum = 30, Value = 1 };
        private readonly DataGridView libraryGrid = Grid();
        private readonly Label holeTitle = new Label();
        private readonly Label basis = new Label();
        private readonly Timer selectionWatch = new Timer { Interval = 400 };
        private Control lengthField, engagementField;
        private Button adopt, addKit, insert, queue;
        private ToolboxCatalog catalog;
        private HoleRecommendation recommendation;
        private object[] selectionSignature;
        private string sourceFolder, openError;
        private bool populating, busyInLibrary;
        internal int LibraryVariantCount { get { return pages.SelectedIndex == LibraryPage && catalog != null ? catalog.Variants.Count : 0; } }

        private TabPage BuildLibrary()
        {
            var tab = new TabPage("标准件选型") { BackColor = Color.White, Padding = new Padding(12) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var height in new[] { 32, 43, 61, 54, 59 })
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));

            holeTitle.Dock = DockStyle.Fill;
            holeTitle.Font = new Font(Font, FontStyle.Bold);
            holeTitle.TextAlign = ContentAlignment.MiddleLeft;
            holeTitle.ForeColor = Color.FromArgb(17, 74, 130);
            holeTitle.AutoEllipsis = true;
            basis.Dock = DockStyle.Fill;
            basis.ForeColor = Color.FromArgb(51, 65, 85);
            basis.AutoEllipsis = true;
            var recommendations = Actions();
            recommendations.Dock = DockStyle.Fill;
            recommendations.Controls.Add(Field("推荐规格", choiceBox));
            engagementField = Field("啮合量 mm", engagementBox);
            recommendations.Controls.Add(engagementField);
            adopt = Action("采用推荐", AdoptRecommendation);
            adopt.Margin = new Padding(0, 20, 6, 0);
            recommendations.Controls.Add(adopt);
            addKit = Action("螺栓套件加入清单", QueueKit);
            addKit.Margin = new Padding(0, 20, 0, 0);
            recommendations.Controls.Add(addKit);

            var find = Actions();
            find.Dock = DockStyle.Fill;
            categoryBox.Items.AddRange(new object[] { "全部类别", "螺栓", "螺钉", "螺母", "垫圈" });
            categoryBox.SelectedIndex = 0;
            find.Controls.Add(Field("类别", categoryBox));
            find.Controls.Add(Field("搜名称或标准号", searchBox));
            var chooseFolder = Action("Toolbox 目录…", ChooseToolbox);
            chooseFolder.Margin = new Padding(0, 20, 6, 0);
            find.Controls.Add(chooseFolder);

            var fields = Actions();
            fields.Dock = DockStyle.Fill;
            fields.Controls.Add(Field("系列与标准", familyBox));
            fields.Controls.Add(Field("公称规格", sizeBox));
            lengthField = Field("长度 mm", lengthBox);
            fields.Controls.Add(lengthField);
            fields.Controls.Add(Field("数量", quantityBox));
            queue = Action("加入清单", QueueVariant);
            queue.Margin = new Padding(0, 20, 0, 0);
            fields.Controls.Add(queue);

            AddText(libraryGrid, "待插入零件", 4);
            AddText(libraryGrid, "标准", 2);
            AddText(libraryGrid, "规格", 2);
            AddText(libraryGrid, "数量", 1);
            libraryGrid.Columns[3].ReadOnly = false;
            libraryGrid.Columns[3].ValueType = typeof(int);
            libraryGrid.CellValidating += ValidateQuantity;
            libraryGrid.CellValueChanged += delegate { UpdateInsertionCount(); };
            libraryGrid.RowsRemoved += delegate { UpdateInsertionCount(); };
            var buttons = Actions();
            buttons.Controls.Add(Action("移除选中", RemoveVariant));
            insert = Action("插入 0 件", InsertLibraryParts, true);
            buttons.Controls.Add(insert);

            layout.Controls.Add(holeTitle, 0, 0);
            layout.Controls.Add(basis, 0, 1);
            layout.Controls.Add(recommendations, 0, 2);
            layout.Controls.Add(find, 0, 3);
            layout.Controls.Add(fields, 0, 4);
            layout.Controls.Add(libraryGrid, 0, 5);
            layout.Controls.Add(buttons, 0, 6);
            tab.Controls.Add(layout);

            categoryBox.SelectedIndexChanged += delegate { if (!populating) FilterFamilies(); };
            searchBox.TextChanged += delegate { if (!populating) FilterFamilies(); };
            familyBox.SelectedIndexChanged += delegate { if (!populating) ChangeFamily(); };
            sizeBox.SelectedIndexChanged += delegate { if (!populating) ChangeSize(); };
            lengthBox.SelectedIndexChanged += delegate { queue.Enabled = SelectedVariant() != null; };
            choiceBox.SelectedIndexChanged += delegate { ShowRecommendationReason(); };
            tab.Enter += delegate { Guard(OpenLibrary); };
            selectionWatch.Tick += delegate { RefreshHole(false); };
            VisibleChanged += delegate { selectionWatch.Enabled = Visible; };
            Disposed += delegate { selectionWatch.Dispose(); };
            UpdateInsertionCount();
            return tab;
        }

        private void OpenLibrary()
        {
            CheckDocument();
            if (catalog == null && openError == null)
            {
                try { LoadCatalog(null); }
                catch (Exception e) { openError = e.Message; }
            }
            RefreshHole(true);
        }

        private void LoadCatalog(string folder)
        {
            var next = new ToolboxCatalog(app, folder);
            if (catalog != null && (next.DatabasePath != catalog.DatabasePath || next.TemplatePath != catalog.TemplatePath))
                libraryGrid.Rows.Clear();
            sourceFolder = folder;
            catalog = next;
            openError = null;
            FilterFamilies();
            SetStatus("本机 Toolbox · " + catalog.Variants.Select(v => v.Family).Distinct().Count() + " 个标准系列 · " +
                catalog.Variants.Count + " 个规格");
        }

        private void ChooseToolbox()
        {
            CheckDocument();
            using (var dialog = new FolderBrowserDialog { Description = @"选择包含 browser\GB 的 Toolbox 目录", ShowNewFolderButton = false,
                SelectedPath = sourceFolder ?? (catalog == null ? "" : System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(catalog.TemplatePath))) })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                LoadCatalog(dialog.SelectedPath);
                RefreshHole(true);
            }
        }

        private void RefreshHole(bool force)
        {
            if (busyInLibrary || IsDisposed || !Visible) return;
            try
            {
                var current = app.ActiveDoc as IModelDoc2;
                if (current == null || !IsFor(current))
                {
                    Hide();
                    selectionSignature = null;
                    return;
                }
                if (pages.SelectedIndex != LibraryPage) return;
                if (catalog == null)
                {
                    holeTitle.Text = "选择本机 Toolbox 目录";
                    basis.Text = openError ?? "先定位标准件模板和规格表。";
                    queue.Enabled = false;
                    adopt.Enabled = false;
                    addKit.Visible = false;
                    engagementField.Visible = false;
                    return;
                }
                queue.Enabled = SelectedVariant() != null;
                var manager = doc.ISelectionManager;
                int count = manager.GetSelectedObjectCount2(-1);
                var signature = Enumerable.Range(1, Math.Min(count, 2)).SelectMany(i => new object[] {
                    manager.GetSelectedObject6(i, -1), manager.GetSelectedObjectsComponent4(i, -1) })
                    .Concat(new object[] { count }).ToArray();
                if (!force && selectionSignature != null && signature.SequenceEqual(selectionSignature)) return;
                selectionSignature = signature;
                recommendation = HoleRecommendation.Read(doc, catalog);
                holeTitle.Text = recommendation.Hole;
                choiceBox.Items.Clear();
                choiceBox.Items.AddRange(recommendation.Parts.Cast<object>().ToArray());
                engagementBox.Value = 0;
                engagementBox.Maximum = (decimal)Math.Min(1000, Math.Max(0, recommendation.ThreadDepth));
                if (choiceBox.Items.Count > 0) choiceBox.SelectedIndex = 0;
                ShowRecommendationReason();
            }
            catch (COMException e)
            {
                if (e.ErrorCode == unchecked((int)0x80010001) || e.ErrorCode == unchecked((int)0x8001010A)) return;
                ShowRecommendationError(e);
            }
            catch (Exception e) { ShowRecommendationError(e); }
        }

        private void ShowRecommendationError(Exception e)
        {
            recommendation = null;
            choiceBox.Items.Clear();
            ShowRecommendationReason();
            holeTitle.Text = "未能读取选中孔";
            basis.Text = e.Message;
        }

        private void ShowRecommendationReason()
        {
            var selected = choiceBox.SelectedItem as RecommendedPart;
            adopt.Enabled = selected != null;
            engagementField.Visible = selected != null && recommendation != null && recommendation.CanEstimateScrewLength;
            addKit.Visible = recommendation != null && recommendation.Kit != null &&
                selected != null && selected.Variant == recommendation.Kit[0].Variant;
            basis.Text = recommendation == null ? "" : recommendation.Reason + (selected == null ? "" : " " + selected.Reason);
        }

        private void AdoptRecommendation()
        {
            var selected = choiceBox.SelectedItem as RecommendedPart;
            if (selected == null) return;
            var variant = selected.Variant;
            bool knowLength = selected.LengthKnown;
            if (engagementField.Visible && engagementBox.Value > 0)
            {
                var withLength = recommendation.ScrewLength(catalog, variant, (double)engagementBox.Value);
                if (withLength != null) { variant = withLength; knowLength = true; }
                else SetStatus("库中没有满足啮合量与可用深度的长度。请复核后手动选型。");
            }
            populating = true;
            try
            {
                categoryBox.SelectedItem = variant.Family.Category;
                searchBox.Clear();
            }
            finally { populating = false; }
            FilterFamilies();
            familyBox.SelectedItem = variant.Family;
            sizeBox.SelectedItem = variant.Size;
            lengthBox.SelectedItem = knowLength && variant.Length > 0 ? LengthText(variant.Length) : null;
            queue.Enabled = SelectedVariant() != null;
        }

        private void FilterFamilies()
        {
            var previous = familyBox.SelectedItem as LibraryFamily;
            var category = categoryBox.SelectedItem as string;
            var query = SearchKey(searchBox.Text);
            populating = true;
            try
            {
                familyBox.Items.Clear();
                if (catalog != null)
                    familyBox.Items.AddRange(catalog.Variants.Select(v => v.Family).Distinct().Where(f =>
                        (category == "全部类别" || f.Category == category) &&
                        (SearchKey(f.Name).Contains(query) || SearchKey(f.Standard).Contains(query))).Cast<object>().ToArray());
                if (familyBox.Items.Count > 0)
                    familyBox.SelectedIndex = previous == null ? 0 : Math.Max(0, familyBox.Items.IndexOf(previous));
            }
            finally { populating = false; }
            ChangeFamily();
        }

        private static string SearchKey(string value) { return value.Replace(" ", "").Replace("/", "").ToUpperInvariant(); }

        private void ChangeFamily()
        {
            var family = familyBox.SelectedItem as LibraryFamily;
            var previous = sizeBox.SelectedItem;
            populating = true;
            try
            {
                sizeBox.Items.Clear();
                if (family != null)
                    sizeBox.Items.AddRange(catalog.Variants.Where(v => v.Family == family).OrderBy(v => v.Nominal)
                        .Select(v => v.Size).Distinct().Cast<object>().ToArray());
                if (previous != null && sizeBox.Items.Contains(previous)) sizeBox.SelectedItem = previous;
            }
            finally { populating = false; }
            ChangeSize();
        }

        private void ChangeSize()
        {
            var family = familyBox.SelectedItem as LibraryFamily;
            var size = sizeBox.SelectedItem as string;
            lengthBox.Items.Clear();
            lengthField.Visible = family != null && family.LengthTable != null;
            if (family != null && size != null && family.LengthTable != null)
                foreach (var v in catalog.Variants.Where(v => v.Family == family && v.Size == size))
                    lengthBox.Items.Add(LengthText(v.Length));
            queue.Enabled = SelectedVariant() != null;
        }

        private static string LengthText(double length) { return length.ToString("0.###", CultureInfo.InvariantCulture); }

        private LibraryVariant SelectedVariant()
        {
            var family = familyBox.SelectedItem as LibraryFamily;
            var size = sizeBox.SelectedItem as string;
            var length = lengthBox.SelectedItem as string;
            if (catalog == null || family == null || size == null || (family.LengthTable != null && length == null)) return null;
            return catalog.Variants.FirstOrDefault(v => v.Family == family && v.Size == size && (v.Length == 0 || LengthText(v.Length) == length));
        }

        private void QueueVariant()
        {
            if (!libraryGrid.EndEdit()) return;
            var variant = SelectedVariant();
            if (variant == null) throw new InvalidOperationException("请选择所需的标准、规格和长度。");
            QueueLines(new[] { new LibraryLine { Variant = variant, Quantity = (int)quantityBox.Value } });
            SetStatus("已加入 " + variant.Family.Name + " " + variant.DisplaySize + "。可直接双击清单数量修改。");
        }

        private void QueueKit()
        {
            if (recommendation == null || recommendation.Kit == null || !libraryGrid.EndEdit()) return;
            QueueLines(recommendation.Kit);
            SetStatus("已加入推荐螺栓套件。可删除任一项或修改数量。");
        }

        private void QueueLines(LibraryLine[] lines)
        {
            var existing = libraryGrid.Rows.Cast<DataGridViewRow>().ToDictionary(r => ((LibraryVariant)r.Tag).Identity);
            foreach (var line in lines)
                if (existing.ContainsKey(line.Variant.Identity) && Convert.ToInt32(existing[line.Variant.Identity].Cells[3].Value) + line.Quantity > 999)
                    throw new InvalidOperationException("单项数量最多 999。");
            foreach (var line in lines)
            {
                DataGridViewRow row;
                existing.TryGetValue(line.Variant.Identity, out row);
                QueueLine(line.Variant, line.Quantity, row);
            }
            UpdateInsertionCount();
        }

        private void QueueLine(LibraryVariant variant, int count, DataGridViewRow row)
        {
            if (row == null)
            {
                int i = libraryGrid.Rows.Add(variant.Family.Name, variant.Family.Standard, variant.DisplaySize, count);
                libraryGrid.Rows[i].Tag = variant;
            }
            else
            {
                row.Cells[3].Value = count + Convert.ToInt32(row.Cells[3].Value);
            }
        }

        private void ValidateQuantity(object sender, DataGridViewCellValidatingEventArgs args)
        {
            if (args.ColumnIndex != 3 || !libraryGrid.IsCurrentCellInEditMode) return;
            int quantity;
            if (!Int32.TryParse(Convert.ToString(args.FormattedValue), out quantity) || quantity < 1 || quantity > 999)
            {
                args.Cancel = true;
                SetStatus("数量请输入 1 到 999 的整数。");
            }
        }

        private void UpdateInsertionCount()
        {
            if (insert == null) return;
            int count = libraryGrid.Rows.Cast<DataGridViewRow>().Sum(row => Convert.ToInt32(row.Cells[3].Value));
            insert.Text = "插入 " + count + " 件";
            insert.Enabled = count > 0;
        }

        private void RemoveVariant()
        {
            if (libraryGrid.CurrentRow == null) return;
            libraryGrid.CancelEdit();
            libraryGrid.Rows.Remove(libraryGrid.CurrentRow);
        }

        private void InsertLibraryParts()
        {
            CheckDocument();
            if (!libraryGrid.EndEdit()) return;
            var selection = libraryGrid.Rows.Cast<DataGridViewRow>().Select(r =>
                new LibraryLine { Variant = (LibraryVariant)r.Tag, Quantity = Convert.ToInt32(r.Cells[3].Value) }).ToArray();
            SetStatus("正在准备并插入本机 Toolbox 零件…");
            status.Update();
            busyInLibrary = true;
            try
            {
                var inserted = LibraryInsertion.Insert(app, doc, selection, LibraryInsertion.CacheDirectory);
                libraryGrid.Rows.Clear();
                SetStatus("已插入 " + inserted.Length + " 件。手工配好后选中这些零件，再点「添加样例」。");
            }
            finally { busyInLibrary = false; }
        }

        private static ComboBox Picker(int width)
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, DropDownWidth = Math.Max(width, 110) };
        }

        private static Control Field(string title, Control input)
        {
            var field = new Panel { Width = input.Width + 6, Height = 54, Margin = new Padding(0, 0, 10, 0) };
            field.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = Color.FromArgb(51, 65, 85), Location = new Point(0, 1) });
            input.Location = new Point(0, 22);
            field.Controls.Add(input);
            return field;
        }
    }
}
