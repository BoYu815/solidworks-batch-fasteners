using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace BatchFasteners
{
    internal sealed partial class FastenerWindow : Form
    {
        private readonly ISldWorks app;
        private const int LibraryPage = 0, SamplesPage = 1, PreviewPage = 2;
        private readonly IModelDoc2 doc;
        private readonly string configuration;
        private readonly TabControl pages = new TabControl();
        private readonly DataGridView parts = Grid();
        private readonly DataGridView holes = Grid();
        private readonly ComboBox group = new ComboBox();
        private readonly ComboBox previewGroup = Picker(135);
        private readonly Label status = new Label();
        private readonly ToolTip details = new ToolTip { AutoPopDelay = 30000, InitialDelay = 350 };
        private readonly List<Sample> samples = new List<Sample>();
        private readonly List<PlacementTarget> targets = new List<PlacementTarget>();
        private readonly HashSet<string> manuallyAdded = new HashSet<string>();
        private List<PartInstance> selectedParts = new List<PartInstance>();
        private Button addSample;
        private Button apply;
        private Button undo;
        private bool updating;
        private int nextSample = 1;
        private BatchResult lastBatch;
        private string lastBatchState;

        internal FastenerWindow(ISldWorks app, IModelDoc2 doc)
        {
            this.app = app; this.doc = doc;
            configuration = doc.ConfigurationManager.ActiveConfiguration.Name;
            Text = "批量紧固件";
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.FromArgb(244, 247, 250);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(756, 550);
            MinimumSize = new Size(706, 475);
            StartPosition = FormStartPosition.Manual;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(Math.Max(area.Left, area.Right - Width - 20), Math.Max(area.Top, Math.Min(area.Top + 142, area.Bottom - Height)));
            ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 10), ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            status.Dock = DockStyle.Fill;
            status.ForeColor = Color.FromArgb(51, 65, 85);
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.AutoEllipsis = true;
            pages.Dock = DockStyle.Fill;
            pages.TabPages.Add(BuildLibrary());
            pages.TabPages.Add(BuildSamples());
            pages.TabPages.Add(BuildPreview());
            layout.Controls.Add(pages, 0, 0);
            layout.Controls.Add(status, 0, 1);
            Controls.Add(layout);
            SetStatus("从图形区选孔，或直接浏览本机标准件。");
            Disposed += delegate { details.Dispose(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        private TabPage BuildSamples()
        {
            var tab = new TabPage("安装样例") { BackColor = Color.White, Padding = new Padding(12) };
            parts.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "选用", Width = 58 });
            AddText(parts, "零件", 4); AddText(parts, "规格配置", 2); AddText(parts, "来源", 1.6F);
            var buttons = Actions();
            buttons.Controls.Add(Action("读取模型选择", delegate { ReadSelection(); }));
            addSample = Action("添加为样例", delegate { CaptureSample(); }, true);
            addSample.Enabled = false;
            buttons.Controls.Add(addSample);
            buttons.Controls.Add(Action("预览孔位", delegate { Scan(); }));
            var samplesRow = Actions();
            samplesRow.Height = 40;
            group.DropDownStyle = ComboBoxStyle.DropDownList;
            group.Width = 275;
            group.Margin = new Padding(0, 7, 8, 0);
            group.SelectedIndexChanged += delegate { Guard(ShowSample); };
            samplesRow.Controls.Add(group);
            samplesRow.Controls.Add(Action("移除样例", delegate { RemoveSample(); }));
            tab.Controls.Add(parts); tab.Controls.Add(samplesRow); tab.Controls.Add(buttons);
            return tab;
        }

        private TabPage BuildPreview()
        {
            var tab = new TabPage("孔位预览") { BackColor = Color.White, Padding = new Padding(12) };
            holes.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "应用", Width = 58 });
            AddText(holes, "样例", 2); AddText(holes, "目标孔位", 5); AddText(holes, "状态", 3);
            holes.CurrentCellDirtyStateChanged += delegate { if (holes.IsCurrentCellDirty) holes.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            holes.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0 && e.ColumnIndex == 0) ResolveChoice(e.RowIndex); };
            holes.CellClick += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0 && e.ColumnIndex != 0) Guard(delegate { Highlight((PlacementTarget)holes.Rows[e.RowIndex].Tag); }); };
            var buttons = Actions();
            buttons.Controls.Add(Action("重新扫描", delegate { Scan(); }));
            buttons.Controls.Add(Action("取消预览", CancelPreview));
            apply = Action("应用选中孔位", delegate { ApplySelected(); }, true);
            apply.Enabled = false;
            buttons.Controls.Add(apply);
            undo = Action("撤销上次批次", delegate { UndoLast(); });
            undo.Enabled = false;
            buttons.Controls.Add(undo);
            var groupButtons = Actions();
            previewGroup.Margin = new Padding(0, 8, 8, 0);
            groupButtons.Controls.Add(previewGroup);
            groupButtons.Controls.Add(Action("高亮该组", HighlightGroup));
            groupButtons.Controls.Add(Action("补选给该组", AddHole));
            tab.Controls.Add(holes); tab.Controls.Add(groupButtons); tab.Controls.Add(buttons);
            return tab;
        }

        internal bool IsFor(IModelDoc2 current)
        {
            return Object.Equals(current, doc) && current.ConfigurationManager.ActiveConfiguration.Name == configuration;
        }
        private void CheckDocument()
        {
            var active = app.ActiveDoc as IModelDoc2;
            if (active == null || !IsFor(active)) throw new InvalidOperationException("请返回添加样例时的装配体和配置。");
        }
        internal void OpenCommand(int action)
        {
            Guard(delegate
            {
                if (action == 3)
                {
                    pages.SelectedIndex = LibraryPage;
                    OpenLibrary();
                }
                else if (action == 0) { pages.SelectedIndex = SamplesPage; ReadSelection(); }
                else if (action == 1 || targets.Count == 0) Scan();
                else { pages.SelectedIndex = PreviewPage; UpdateApplyCount(); SetStatus("核对勾选的孔位，再点应用。"); }
            });
        }

        private void ReadSelection()
        {
            CheckDocument();
            var manager = doc.ISelectionManager;
            var selection = new Dictionary<string, PartInstance>();
            for (int i = 1; i <= manager.GetSelectedObjectCount2(-1); i++)
            {
                var c = manager.GetSelectedObject6(i, -1) as IComponent2 ?? manager.GetSelectedObjectsComponent4(i, -1) as IComponent2;
                if (c != null && c.GetModelDoc2() is IPartDoc && c.Transform2 != null) selection[c.Name2] = PartInstance.Read(c);
            }
            selectedParts = selection.Values.ToList();
            FillParts(selectedParts, true);
            addSample.Enabled = selectedParts.Count > 0;
            status.Text = selectedParts.Count == 0 ? "在模型或设计树中选中紧固件，再点读取模型选择。" : "已读取 " + selectedParts.Count + " 个零件。勾选整套或需要复制的零件。";
        }

        private void CaptureSample()
        {
            CheckDocument();
            parts.EndEdit();
            var names = selectedParts.Where((p, i) => (bool)parts.Rows[i].Cells[0].Value).Select(p => p.Name).ToArray();
            if (names.Length == 0) throw new InvalidOperationException("至少勾选一个样例零件。");
            if (samples.Any(s => s.Members.Select(m => m.Name).OrderBy(n => n).SequenceEqual(names.OrderBy(n => n))))
                throw new InvalidOperationException("这组样例已经添加。");
            var sample = Sample.Capture(new AssemblyScan(doc), "样例 " + nextSample, names);
            nextSample++;
            samples.Add(sample);
            group.Items.Add(sample.Title + " · " + Path.GetFileNameWithoutExtension(sample.Members[0].Path) + " · " + sample.Members.Length + " 件");
            group.SelectedIndex = samples.Count - 1;
            targets.Clear();
            manuallyAdded.Clear();
            UpdateGrid();
            doc.ClearSelection2(true);
            status.Text = "已添加 " + sample.Title + "。可继续添加样例或预览孔位。";
        }

        private void RemoveSample()
        {
            if (group.SelectedIndex < 0) return;
            int i = group.SelectedIndex;
            samples.RemoveAt(i);
            group.Items.RemoveAt(i);
            if (group.Items.Count > 0) group.SelectedIndex = Math.Min(i, group.Items.Count - 1);
            targets.Clear();
            manuallyAdded.Clear();
            UpdateGrid();
            status.Text = "当前有 " + samples.Count + " 组样例。";
        }

        private void ShowSample()
        {
            selectedParts.Clear();
            addSample.Enabled = false;
            if (group.SelectedIndex < 0 || group.SelectedIndex >= samples.Count) { parts.Rows.Clear(); return; }
            CheckDocument();
            FillParts(samples[group.SelectedIndex].Members, false);
        }

        private void FillParts(IEnumerable<PartInstance> members, bool editable)
        {
            parts.Rows.Clear();
            parts.Columns[0].ReadOnly = !editable;
            foreach (var part in members)
            {
                var model = (IModelDoc2)part.Component.GetModelDoc2();
                parts.Rows.Add(true, Path.GetFileNameWithoutExtension(part.Path), part.Configuration,
                    model.Extension.ToolboxPartType != 0 ? "Toolbox" : "零件文件");
            }
        }

        private void Scan()
        {
            CheckDocument();
            if (samples.Count == 0) throw new InvalidOperationException("请先添加至少一组已配合的样例。");
            SetStatus("正在读取孔位和承压面…");
            status.Update();
            var scan = new AssemblyScan(doc);
            var fresh = samples.Select(s => Sample.Capture(scan, s.Title, s.Members.Select(p => p.Name))).ToArray();
            var found = fresh.SelectMany(s => Matcher.Preview(scan, s)).ToArray();
            samples.Clear(); samples.AddRange(fresh);
            targets.Clear(); targets.AddRange(found);
            manuallyAdded.Clear();
            UpdateGrid();
            pages.SelectedIndex = PreviewPage;
            var oldGroup = previewGroup.SelectedItem;
            previewGroup.Items.Clear();
            previewGroup.Items.AddRange(samples.Select(s => (object)s.Title).ToArray());
            previewGroup.SelectedIndex = oldGroup == null ? 0 : Math.Max(0, previewGroup.Items.IndexOf(oldGroup));
            HighlightGroup();
        }

        private void HighlightGroup()
        {
            CheckDocument();
            var title = previewGroup.SelectedItem as string;
            if (title == null) return;
            var matching = targets.Where(t => t.Sample.Title == title).ToArray();
            doc.ClearSelection2(true);
            var data = doc.ISelectionManager.CreateSelectData();
            foreach (var t in matching.Where(t => t.CanApply)) ((IEntity)t.Anchor.Entity).Select4(true, data);
            doc.GraphicsRedraw2();
            SetStatus(String.Join("   ·   ", samples.Select(s => s.Title + "  " +
                targets.Count(t => t.Sample.Title == s.Title && t.CanApply) + " 处可装")) +
                "   ·   " + targets.Count(t => t.Complete) + " 处已装齐");
        }

        private void CancelPreview()
        {
            CheckDocument();
            targets.Clear();
            manuallyAdded.Clear();
            UpdateGrid();
            doc.ClearSelection2(true);
            doc.GraphicsRedraw2();
            SetStatus("已取消预览。");
        }

        private void AddHole()
        {
            CheckDocument();
            var sample = samples.FirstOrDefault(s => s.Title == previewGroup.SelectedItem as string);
            if (sample == null) throw new InvalidOperationException("请在预览中选择样例组。");
            var scan = new AssemblyScan(doc);
            var selected = doc.ISelectionManager;
            if (selected.GetSelectedObjectCount2(-1) != 1) throw new InvalidOperationException("先在模型中只选一个孔的圆柱面或圆边。");
            var comp = selected.GetSelectedObjectsComponent4(1, -1) as IComponent2;
            PartInstance part;
            if (comp == null || !scan.Parts.TryGetValue(comp.Name2, out part)) throw new InvalidOperationException("请选择已解析的顶层零件孔位。");
            var refFace = SurfaceRef.Read(part, selected.GetSelectedObject6(1, -1), true);
            if (refFace == null || refFace.Kind == SurfaceKind.Plane) throw new InvalidOperationException("请选择孔的圆柱面或圆边。");
            sample = Sample.Capture(scan, sample.Title, sample.Members.Select(p => p.Name));
            var target = Matcher.Manual(scan, sample, refFace);
            if (target == null) throw new InvalidOperationException("该孔的轴线、厚度或承压面与样例不匹配。");
            if (!targets.Any(t => t.Sample.Title == sample.Title && t.SameSite(target)))
            {
                targets.Add(target);
                manuallyAdded.Add(target.Key);
            }
            UpdateGrid();
            Highlight(target);
            status.Text = sample.Title + " 已定位 " + target.Site;
        }

        private void UpdateGrid()
        {
            updating = true;
            try
            {
                holes.Rows.Clear();
                foreach (var target in targets)
                {
                    bool multiple = target.CanApply && targets.Any(other => other != target && other.CanApply && target.SameSite(other));
                    int i = holes.Rows.Add(target.CanApply && !multiple, target.Sample.Title, target.Site,
                        target.Complete ? "已装齐" : target.Problem ?? (multiple ? "请指定样例" : "可安装"));
                    var row = holes.Rows[i];
                    row.Tag = target;
                    row.Cells[0].ReadOnly = !target.CanApply;
                    if (row.Cells[0].ReadOnly) row.DefaultCellStyle.ForeColor = Color.FromArgb(100, 116, 139);
                }
            }
            finally { updating = false; }
            UpdateApplyCount();
        }

        private void ResolveChoice(int index)
        {
            if (updating) return;
            if ((bool)holes.Rows[index].Cells[0].Value)
            {
                var chosen = (PlacementTarget)holes.Rows[index].Tag;
                foreach (DataGridViewRow row in holes.Rows)
                    if (row.Index != index && chosen.SameSite((PlacementTarget)row.Tag)) row.Cells[0].Value = false;
            }
            UpdateApplyCount();
        }

        private void UpdateApplyCount()
        {
            var chosen = holes.Rows.Cast<DataGridViewRow>().Where(row => (bool)row.Cells[0].Value)
                .Select(row => (PlacementTarget)row.Tag).ToArray();
            apply.Enabled = chosen.Length > 0;
            apply.Text = "安装 " + chosen.Length + " 处 · " + chosen.Sum(t => t.Sample.Members.Length) + " 件";
        }

        private void Highlight(PlacementTarget target)
        {
            CheckDocument();
            doc.ClearSelection2(true);
            var data = doc.ISelectionManager.CreateSelectData();
            ((IEntity)target.Anchor.Entity).Select4(false, data);
            doc.GraphicsRedraw2();
        }

        private void ApplySelected()
        {
            CheckDocument();
            holes.EndEdit();
            var chosen = holes.Rows.Cast<DataGridViewRow>().Where(row => (bool)row.Cells[0].Value).Select(row => (PlacementTarget)row.Tag).ToArray();
            if (chosen.Length == 0) throw new InvalidOperationException("请至少勾选一个可安装孔位。");
            SetStatus("正在复核并创建配合…");
            status.Update();
            var scan = new AssemblyScan(doc);
            var fresh = new List<PlacementTarget>();
            var unavailable = new List<string>();
            foreach (var batch in chosen.GroupBy(t => t.Sample.Title))
            {
                var source = batch.First().Sample;
                Sample sample;
                try { sample = Sample.Capture(scan, source.Title, source.Members.Select(p => p.Name)); }
                catch (InvalidOperationException e)
                {
                    unavailable.AddRange(batch.Select(t => t.Site + " · " + e.Message));
                    continue;
                }
                var candidates = Matcher.Preview(scan, sample);
                foreach (var old in batch)
                {
                    var next = candidates.SingleOrDefault(t => t.SameSite(old));
                    if (next == null && manuallyAdded.Contains(old.Key) && scan.Parts.ContainsKey(old.Anchor.Part.Name))
                    {
                        var anchor = scan.Parts[old.Anchor.Part.Name].Surfaces.FirstOrDefault(f => f.Kind == SurfaceKind.Cylinder && f.Inner &&
                            (f.Center - old.Anchor.Center).Length < Sw.Tolerance && Sw.Near(f.Radius, old.Anchor.Radius));
                        if (anchor != null) next = Matcher.Manual(scan, sample, anchor);
                    }
                    if (next == null) unavailable.Add(old.Site + " · 孔位或配合面已变化");
                    else fresh.Add(next);
                }
            }
            var result = fresh.Count == 0 ? new BatchResult() : Placement.Apply(doc, fresh);
            result.Skipped.AddRange(unavailable);
            if (result.Good.Count > 0)
            {
                lastBatch = result;
                lastBatchState = AssemblyState();
                undo.Enabled = true;
            }
            string rescan = "";
            try { Scan(); }
            catch (InvalidOperationException e) { rescan = "\n" + e.Message; }
            var summary = "安装 " + result.Good.Count + "   ·   跳过 " + result.Skipped.Count + "   ·   失败 " + result.Failed.Count;
            var problems = result.Skipped.Concat(result.Failed).ToArray();
            SetStatus(summary + (problems.Length == 0 && rescan == "" ? "" : "   ·   悬停查看详情"),
                summary + "\n" + String.Join("\n", problems) + rescan);
        }

        private string AssemblyState()
        {
            return String.Join("\n", Placement.Components((IAssemblyDoc)doc).Values.OrderBy(c => c.Name2)
                .Select(c => c.Name2 + "|" + c.ReferencedConfiguration + "|" + c.GetSuppression2() + "|" + Position(c)))
                + "\n" + String.Join("\n", Placement.MateFeatures(doc).Select(f => f.Name + "|" + f.IsSuppressed()));
        }

        private static string Position(IComponent2 component)
        {
            var transform = component.Transform2;
            return transform == null ? "" : String.Join(",", ((double[])transform.ArrayData).Take(12).Select(v => Math.Round(v, 7)));
        }

        private void UndoLast()
        {
            CheckDocument();
            if (lastBatch == null) return;
            if (AssemblyState() != lastBatchState) throw new InvalidOperationException("上次批次后装配体已变化，请依次使用 SOLIDWORKS 撤销命令。");
            Placement.Remove(doc, lastBatch.AddedMates.ToArray(), lastBatch.Created.ToArray());
            lastBatch = null;
            undo.Enabled = false;
            Scan();
            status.Text = "已撤销上次安装批次。";
        }

        private Button Action(string text, Action action, bool primary = false)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 31, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 5, 8, 3), Padding = new Padding(10, 0, 10, 0),
                BackColor = primary ? Color.FromArgb(17, 94, 180) : Color.White, ForeColor = primary ? Color.White : Color.FromArgb(30, 41, 59) };
            button.FlatAppearance.BorderColor = primary ? button.BackColor : Color.FromArgb(199, 211, 225);
            button.Click += delegate { Guard(action); };
            return button;
        }

        private void Guard(Action action)
        {
            try { action(); }
            catch (Exception e) { SetStatus(e.Message); }
        }

        private void SetStatus(string message, string fullText = null)
        {
            status.Text = message;
            details.SetToolTip(status, fullText ?? message);
        }

        private static FlowLayoutPanel Actions()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false };
        }

        private static void AddText(DataGridView grid, string title, float weight)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = title, ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = weight });
        }

        private static DataGridView Grid()
        {
            var grid = new DataGridView { Dock = DockStyle.Fill, BackgroundColor = Color.White, GridColor = Color.FromArgb(225, 232, 240),
                BorderStyle = BorderStyle.FixedSingle, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal };
            grid.RowTemplate.Height = 32;
            grid.ColumnHeadersHeight = 34;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(231, 239, 249);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(218, 235, 252);
            grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(15, 23, 42);
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
            return grid;
        }
    }
}
