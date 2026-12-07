using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;

[assembly: AssemblyTitle("批量紧固件")]
[assembly: AssemblyVersion("0.3.0.0")]
[assembly: ComVisible(false)]

namespace BatchFasteners
{
    [ComVisible(true)]
    [Guid("38749CEA-32C4-453A-8A45-4C429376D529")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IBatchFastenerCommands
    {
        [DispId(1)] void AddSample();
        [DispId(2)] void PreviewHoles();
        [DispId(3)] void ApplyMates();
        [DispId(4)] void OpenStandardParts();
        [DispId(5)] int EnableInAssembly();
        [DispId(6)] bool HasStandardPartsCommand();
        [DispId(7)] string GetToolbarLabels();
        [DispId(8)] int GetVisibleLibraryVariantCount();
    }

    [ComVisible(true)]
    [Guid("51FF61F1-05D8-4779-91CD-4FE5510232E2")]
    [ProgId("BatchFasteners.SolidWorksAddin")]
    [ClassInterface(ClassInterfaceType.None)]
    [ComDefaultInterface(typeof(IBatchFastenerCommands))]
    public sealed class Addin : ISwAddin, IBatchFastenerCommands
    {
        private const int LegacyGroupId = 64270;
        private const int PreviousGroupId = 64271;
        private const int GroupId = 64272;
        private const string Title = "批量紧固件";
        private static readonly string[] ToolbarLabels = { "标准件选型", "添加样例", "预览孔位", "应用配合" };
        private ISldWorks app;
        private ICommandManager commands;
        private FastenerWindow window;
        private int[] toolbarIds;

        public bool ConnectToSW(object application, int cookie)
        {
            try
            {
                app = (ISldWorks)application;
                if (!app.SetAddinCallbackInfo2(0, this, cookie)) return false;
                commands = (ICommandManager)app.GetCommandManager(cookie);
                int error = 0;
                object savedIds;
                bool update = !commands.GetGroupDataFromRegistry(GroupId, out savedIds) ||
                    !((savedIds as int[]) ?? new int[0]).OrderBy(i => i).SequenceEqual(new[] { 1, 2, 3, 4 });
                if (update)
                {
                    var staleTab = commands.GetCommandTab(2, Title);
                    if (staleTab != null && !commands.RemoveCommandTab(staleTab))
                        throw new InvalidOperationException("无法更新旧版批量紧固件标签。");
                    commands.RemoveCommandGroup2(LegacyGroupId, false);
                    commands.RemoveCommandGroup2(PreviousGroupId, false);
                }
                var group = commands.CreateCommandGroup2(GroupId, Title, "插入标准件并复制安装配合", Title, -1, update, ref error);
                if (group == null) throw new InvalidOperationException("无法创建命令组 " + error);
                string directory = Path.Combine(Path.GetDirectoryName(typeof(Addin).Assembly.Location), "icons");
                var scales = new[] { 20, 32, 40, 64, 96, 128 };
                var icons = scales.Select(n => Path.Combine(directory, "commands-" + n + ".png")).ToArray();
                var mains = scales.Select(n => Path.Combine(directory, "main-" + n + ".png")).ToArray();
                if (icons.Concat(mains).All(File.Exists)) { group.IconList = icons; group.MainIconList = mains; }
                int d = group.AddCommandItem2(ToolbarLabels[0], -1, "选孔推荐，或直接从本机 Toolbox 选型插入", ToolbarLabels[0], 3, "OpenStandardParts", "EnableInAssembly", 4, 3);
                int a = group.AddCommandItem2(ToolbarLabels[1], -1, "记录选中零件的配置与配合", ToolbarLabels[1], 0, "AddSample", "EnableInAssembly", 1, 3);
                int b = group.AddCommandItem2(ToolbarLabels[2], -1, "扫描候选孔位并确认样例", ToolbarLabels[2], 1, "PreviewHoles", "EnableInAssembly", 2, 3);
                int c = group.AddCommandItem2(ToolbarLabels[3], -1, "确认后复制零件与配合", ToolbarLabels[3], 2, "ApplyMates", "EnableInAssembly", 3, 3);
                group.HasToolbar = true;
                group.HasMenu = true;
                if (a < 0 || b < 0 || c < 0 || d < 0 || !group.Activate()) throw new InvalidOperationException("无法启用命令组。");
                toolbarIds = new[] { group.get_CommandID(d), group.get_CommandID(a), group.get_CommandID(b), group.get_CommandID(c) };
                if (toolbarIds.Any(id => id <= 0) || toolbarIds.Distinct().Count() != ToolbarLabels.Length)
                    throw new InvalidOperationException("SOLIDWORKS 返回了重复或无效的命令编号。");
                var tab = commands.GetCommandTab(2, Title);
                if (tab != null && !ReadTabIds(tab).OrderBy(id => id).SequenceEqual(toolbarIds.OrderBy(id => id)))
                {
                    if (!commands.RemoveCommandTab(tab)) throw new InvalidOperationException("无法更新批量紧固件标签。");
                    tab = null;
                }
                if (tab == null)
                {
                    tab = commands.AddCommandTab(2, Title);
                    if (tab == null || !tab.AddCommandTabBox().AddCommands(toolbarIds, new[] { 2, 2, 2, 2 }))
                        throw new InvalidOperationException("无法创建装配体工具栏。");
                }
                return true;
            }
            catch (Exception failure)
            {
                app.IFrameObject().SetStatusBarText(Title + " · " + failure.Message);
                return false;
            }
        }

        public bool DisconnectFromSW()
        {
            if (window != null) window.Dispose();
            window = null;
            if (commands != null) commands.RemoveCommandGroup2(GroupId, true);
            commands = null;
            app = null;
            return true;
        }

        public int EnableInAssembly()
        {
            var doc = app == null ? null : app.ActiveDoc as IModelDoc2;
            return doc != null && doc.GetType() == 2 ? 1 : 0;
        }
        public void AddSample() { OpenWindow(0); }
        public void PreviewHoles() { OpenWindow(1); }
        public void ApplyMates() { OpenWindow(2); }
        public void OpenStandardParts() { OpenWindow(3); }
        public bool HasStandardPartsCommand()
        {
            return toolbarIds != null && commands != null &&
                ReadTabIds(commands.GetCommandTab(2, Title)).Count(id => id == toolbarIds[0]) == 1;
        }
        public string GetToolbarLabels()
        {
            if (toolbarIds == null || commands == null) return "";
            var names = Enumerable.Range(0, ToolbarLabels.Length).ToDictionary(i => toolbarIds[i], i => ToolbarLabels[i]);
            return String.Join(" | ", ReadTabIds(commands.GetCommandTab(2, Title)).Select(id => names.ContainsKey(id) ? names[id] : id.ToString()));
        }
        public int GetVisibleLibraryVariantCount() { return window != null && window.Visible ? window.LibraryVariantCount : 0; }

        private static IEnumerable<int> ReadTabIds(ICommandTab tab)
        {
            if (tab == null) yield break;
            foreach (var box in Sw.Items(tab.CommandTabBoxes()).OfType<ICommandTabBox>())
            {
                object ids, styles;
                box.GetCommands(out ids, out styles);
                var entries = ids as int[];
                if (entries == null) continue;
                foreach (int id in entries) yield return id;
            }
        }

        private void OpenWindow(int action)
        {
            try
            {
                var doc = app.ActiveDoc as IModelDoc2;
                if (doc == null || doc.GetType() != 2) return;
                if (window == null || window.IsDisposed || !window.IsFor(doc))
                {
                    if (window != null) window.Dispose();
                    window = new FastenerWindow(app, doc);
                    window.Show(new OwnerWindow(new IntPtr(app.IFrameObject().GetHWndx64())));
                }
                if (!window.Visible) window.Show();
                window.Activate();
                window.OpenCommand(action);
            }
            catch (Exception e) { app.IFrameObject().SetStatusBarText(Title + " · " + e.Message); }
        }

        private sealed class OwnerWindow : IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal OwnerWindow(IntPtr handle) { Handle = handle; }
        }
    }
}
