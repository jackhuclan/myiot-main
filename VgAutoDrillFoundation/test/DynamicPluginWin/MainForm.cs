using DemoContract;
using VgAutoDrill.Infrastructure.Plugin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Text;

namespace DynamicPluginWin;

internal sealed class MainForm : Form
{
    private readonly IPluginPackageManager _packageManager;
    private readonly IGreetingPlugin _defaultGreetingPlugin;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MainForm> _logger;
    private readonly Dictionary<string, PluginListItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IPluginInfo> _infoCache = new(StringComparer.OrdinalIgnoreCase);

    private TextBox _directoryTextBox = null!;
    private Button _browseButton = null!;
    private Button _refreshButton = null!;
    private Button _loadButton = null!;
    private Button _unloadButton = null!;
    private ListView _pluginListView = null!;
    private TextBox _detailTextBox = null!;
    private TextBox _logTextBox = null!;
    private ToolStripStatusLabel _statusLabel = null!;
    private bool _busy;

    public MainForm(IPluginPackageManager packageManager,
        IGreetingPlugin defaultGreetingPlugin,
        IConfiguration configuration,
        ILogger<MainForm> logger)
    {
        _packageManager = packageManager ?? throw new ArgumentNullException(nameof(packageManager));
        _defaultGreetingPlugin = defaultGreetingPlugin ?? throw new ArgumentNullException(nameof(defaultGreetingPlugin));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        BuildUi();

        _directoryTextBox.Text = Path.Combine(AppContext.BaseDirectory, "packages");
        AppendLog($"默认包源目录（.nupkg）：{_directoryTextBox.Text}");

        Load += (_, _) =>
        {
            try
            {
                AppendLog($"插件问候：{_defaultGreetingPlugin.Greet(nameof(MainForm))}");
            }
            catch (Exception ex)
            {
                AppendLog($"插件问候失败：{ex.Message}", true, ex);
            }

            DiscoverAndRefresh();
        };
        FormClosed += (_, _) =>
        {
            try
            {
                // 关闭界面时释放已加载插件，触发 OnUnloading 与加载上下文卸载
                _packageManager.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                _logger.LogError(ex, "关闭界面时释放插件失败");
            }
        };
    }

    private void BuildUi()
    {
        Text = "DynamicPluginWin - NuGet 包插件加载与卸载演示";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 620);
        ClientSize = new Size(1060, 720);
        Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        AutoScaleMode = AutoScaleMode.Dpi;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(8)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 54F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 23F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 23F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 插件目录选择栏
        var topPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1
        };
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var directoryLabel = new Label
        {
            Text = "包源目录（.nupkg）：",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 4, 0)
        };
        _directoryTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 6, 3)
        };
        _browseButton = new Button { Text = "浏览...", AutoSize = true, MinimumSize = new Size(80, 28) };
        _refreshButton = new Button { Text = "刷新发现", AutoSize = true, MinimumSize = new Size(80, 28) };
        _browseButton.Click += (_, _) => BrowseDirectory();
        _refreshButton.Click += (_, _) => DiscoverAndRefresh();

        topPanel.Controls.Add(directoryLabel, 0, 0);
        topPanel.Controls.Add(_directoryTextBox, 1, 0);
        topPanel.Controls.Add(_browseButton, 2, 0);
        topPanel.Controls.Add(_refreshButton, 3, 0);
        root.Controls.Add(topPanel, 0, 0);

        // 插件列表
        _pluginListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            GridLines = true,
            Margin = new Padding(0, 6, 0, 6)
        };
        _pluginListView.Columns.Add("插件名称", 200);
        _pluginListView.Columns.Add("程序集", 180);
        _pluginListView.Columns.Add("显示名称", 220);
        _pluginListView.Columns.Add("版本", 90);
        _pluginListView.Columns.Add("插件路径", 320);
        _pluginListView.Columns.Add("状态", 90);
        _pluginListView.SelectedIndexChanged += (_, _) =>
        {
            UpdateDetails();
            UpdateActionState();
        };
        root.Controls.Add(_pluginListView, 0, 1);

        // 操作按钮
        var actionPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 6)
        };
        _loadButton = new Button { Text = "加载选中", AutoSize = true, MinimumSize = new Size(100, 30) };
        _unloadButton = new Button { Text = "卸载选中", AutoSize = true, MinimumSize = new Size(100, 30) };
        _loadButton.Click += (_, _) => LoadSelectedAsync();
        _unloadButton.Click += (_, _) => UnloadSelectedAsync();
        actionPanel.Controls.Add(_loadButton);
        actionPanel.Controls.Add(_unloadButton);
        root.Controls.Add(actionPanel, 0, 2);

        // 插件信息
        var detailGroup = new GroupBox
        {
            Text = "插件信息",
            Dock = DockStyle.Fill,
            Padding = new Padding(8)
        };
        _detailTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window
        };
        detailGroup.Controls.Add(_detailTextBox);
        root.Controls.Add(detailGroup, 0, 3);

        // 运行状态与错误信息
        var logGroup = new GroupBox
        {
            Text = "运行状态与错误信息",
            Dock = DockStyle.Fill,
            Padding = new Padding(8)
        };
        _logTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window
        };
        logGroup.Controls.Add(_logTextBox);
        root.Controls.Add(logGroup, 0, 4);

        // 状态栏
        var statusStrip = new StatusStrip { Dock = DockStyle.Fill };
        _statusLabel = new ToolStripStatusLabel
        {
            Text = "就绪",
            Spring = true,
            TextAlign = ContentAlignment.MiddleLeft
        };
        statusStrip.Items.Add(_statusLabel);
        root.Controls.Add(statusStrip, 0, 5);

        Controls.Add(root);
        UpdateDetails();
        UpdateActionState();
    }

    private PluginListItem? SelectedItem
    {
        get
        {
            if (_pluginListView.SelectedItems.Count == 0) return null;
            return _pluginListView.SelectedItems[0].Tag as PluginListItem;
        }
    }

    private void BrowseDirectory()
    {
        if (_busy) return;

        using var dialog = new FolderBrowserDialog
        {
            Description = "选择 NuGet 包源目录（存放 .nupkg）",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(_directoryTextBox.Text)
                ? _directoryTextBox.Text
                : AppContext.BaseDirectory
        };

        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        _directoryTextBox.Text = dialog.SelectedPath;
        DiscoverAndRefresh();
    }

    private void DiscoverAndRefresh()
    {
        if (_busy) return;

        var directory = _directoryTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(directory))
        {
            AppendLog("包源目录不能为空。", true);
            SetStatus("包源目录为空");
            return;
        }

        if (!Directory.Exists(directory))
        {
            _items.Clear();
            RebuildList();
            AppendLog($"包源目录不存在：{directory}", true);
            SetStatus("包源目录不存在");
            return;
        }

        var selectedName = SelectedItem?.DiscoveredPackage.PackageId;
        PluginDiscoveryResult result;
        try
        {
            result = _packageManager.Discover(directory);
        }
        catch (Exception ex)
        {
            AppendLog($"扫描包源目录失败：{ex.GetType().Name}: {ex.Message}", true, ex);
            SetStatus("扫描包源目录失败");
            return;
        }

        foreach (var error in result.Errors)
        {
            AppendLog(error, true);
        }

        var nextItems = new Dictionary<string, PluginListItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var discovered in result.Plugins)
        {
            var item = new PluginListItem
            {
                DiscoveredPackage = discovered,
                IsDiscovered = discovered != null
            };

            var handle = _packageManager.Find(discovered.PackageId);
            if (handle is not null)
            {
                item.Handle = handle;
                item.Info = ResolveInfo(handle);
            }
            else if (_items.TryGetValue(discovered.PackageId, out var old))
            {
                // 保留上次加载失败信息，方便刷新后仍能看到原因
                item.LoadError = old.LoadError;
            }

            nextItems[discovered.PackageId] = item;
        }

        // 已加载但不在当前扫描目录中的插件也保留在列表里，避免状态丢失
        foreach (var handle in _packageManager.Plugins)
        {
            if (nextItems.ContainsKey(handle.Package.PackageId)) continue;

            nextItems[handle.Package.PackageId] = new PluginListItem
            {
                DiscoveredPackage = new PluginPackageEntry
                {
                    SetupItemName = handle.Package.SetupItemName,
                    PackageId = handle.Package.PackageId,
                    PackageVersion = handle.Package.PackageVersion,
                    PackageDescription = handle.Package.PackageDescription,
                    PackageSource = handle.Package.PackageSource,
                    PackagePath = handle.Package.PackagePath,
                    PackageCache = handle.Package.PackageCache,
                    EntryAssembly = Path.GetFileName(handle.Package.PackagePath),
                    TargetFramework = handle.Package.TargetFramework,
                    PackageName = handle.Package.PackageName,
                    Enabled = handle.Package.Enabled,
                    ForceReinstall = handle.Package.ForceReinstall
                },
                IsDiscovered = false,
                Handle = handle,
                Info = ResolveInfo(handle)
            };
        }

        _items.Clear();
        foreach (var pair in nextItems)
        {
            _items[pair.Key] = pair.Value;
        }

        RebuildList(selectedName);
        SetStatus($"发现 {result.Plugins.Count} 个包插件，已加载 {_packageManager.Plugins.Count} 个。");
        AppendLog($"包发现完成：包源 {directory}，共发现 {result.Plugins.Count} 个包插件。");
    }

    private async void LoadSelectedAsync()
    {
        var item = SelectedItem;
        if (item is null || item.IsLoaded || _busy) return;

        var discoveredPackage = item.DiscoveredPackage;
        var name = discoveredPackage.PackageId;

        SetBusy(true, $"正在解析并加载 {name} ...");
        try
        {
            var handle = await Task.Run(() => _packageManager.LoadPackageAsync(discoveredPackage));
            if (IsDisposed) return;

            item.Handle = handle;
            item.LoadError = null;
            var info = handle.GetService<IPluginInfo>();
            item.Info = info;
            if (info is not null) _infoCache[name] = info;

            AppendLog($"插件已加载：{name}（{discoveredPackage.PackageId} {discoveredPackage.PackageVersion}，程序集 {item.AssemblyFileName}）。");
            if (info is null)
                AppendLog($"插件 {name} 未注册 IPluginInfo，界面仅显示基础信息。");

            // 仅当插件容器注册了 IGreetingPlugin（如 DynamicPlugin）时调用 Greet 并输出结果
            if (handle.GetService<IGreetingPlugin>() is { } greetingPlugin)
            {
                var greetingResult = greetingPlugin.Greet(name);
                AppendLog($"插件问候结果：{greetingResult}");
            }
        }
        catch (Exception ex)
        {
            item.LoadError = $"{ex.GetType().Name}: {ex.Message}";
            AppendLog($"加载插件 {name} 失败：{item.LoadError}", true, ex);
            if (!IsDisposed)
            {
                MessageBox.Show(this,
                    $"加载插件失败：{ex.Message}",
                    "加载失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                SetBusy(false, null);
                RebuildList(name);
                SetStatus($"已加载 {_packageManager.Plugins.Count} 个插件。");
            }
        }
    }

    private async void UnloadSelectedAsync()
    {
        var item = SelectedItem;
        if (item is null || !item.IsLoaded || _busy) return;

        var name = item.DiscoveredPackage.PackageId;
        var packageId = item.DiscoveredPackage.PackageId;
        SetBusy(true, $"正在卸载 {name} ...");
        try
        {
            var unloaded = await _packageManager.UnloadAsync(packageId);
            if (IsDisposed) return;

            item.Handle = null;
            item.Info = null;
            item.LoadError = null;
            _infoCache.Remove(name);

            // 不在当前扫描目录中的已加载插件，卸载后从列表移除
            if (!item.IsDiscovered) _items.Remove(name);

            AppendLog(unloaded
                ? $"插件已卸载：{name}，服务容器与加载上下文已释放。"
                : $"插件 {name} 当前未加载，无需卸载。");
        }
        catch (Exception ex)
        {
            item.LoadError = $"{ex.GetType().Name}: {ex.Message}";
            AppendLog($"卸载插件 {name} 失败：{item.LoadError}", true, ex);
            if (!IsDisposed)
            {
                MessageBox.Show(this,
                    $"卸载插件失败：{ex.Message}",
                    "卸载失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                SetBusy(false, null);
                RebuildList(name);
                SetStatus($"已加载 {_packageManager.Plugins.Count} 个插件。");
            }
        }
    }

    private IPluginInfo? ResolveInfo(PluginHandle handle)
    {
        if (_infoCache.TryGetValue(handle.Package.PackageId, out var cached))
            return cached;

        var info = handle.GetService<IPluginInfo>();
        if (info is not null) _infoCache[handle.Package.PackageId] = info;
        return info;
    }

    private void RebuildList(string? selectName = null)
    {
        if (selectName is null) selectName = SelectedItem?.DiscoveredPackage.PackageId;

        _pluginListView.BeginUpdate();
        try
        {
            _pluginListView.Items.Clear();
            foreach (var item in _items.Values.OrderBy(x => x.DiscoveredPackage.PackageId, StringComparer.OrdinalIgnoreCase))
            {
                var package = item.DiscoveredPackage;
                var row = new ListViewItem(package.PackageId) { Tag = item };
                row.SubItems.Add(item.AssemblyFileName);
                row.SubItems.Add(!string.IsNullOrWhiteSpace(item.Info?.DisplayName)
                    ? item.Info!.DisplayName
                    : string.IsNullOrWhiteSpace(package.PackageName) ? "—" : package.PackageName!);
                row.SubItems.Add(!string.IsNullOrWhiteSpace(item.Info?.Version)
                    ? item.Info!.Version
                    : string.IsNullOrWhiteSpace(package.PackageVersion) ? "—" : package.PackageVersion);
                row.SubItems.Add(string.IsNullOrWhiteSpace(package.PackagePath) ? "—" : package.PackagePath);
                row.SubItems.Add(GetStateText(item));

                if (!item.IsLoaded && item.LoadError is not null)
                    row.ForeColor = Color.Firebrick;

                _pluginListView.Items.Add(row);

                if (selectName is not null &&
                    string.Equals(item.DiscoveredPackage.PackageId, selectName, StringComparison.OrdinalIgnoreCase))
                {
                    row.Selected = true;
                    row.Focused = true;
                }
            }
        }
        finally
        {
            _pluginListView.EndUpdate();
        }

        UpdateDetails();
        UpdateActionState();
    }

    private void UpdateDetails()
    {
        var item = SelectedItem;
        if (item is null)
        {
            _detailTextBox.Text = "请在列表中选择一个插件。";
            return;
        }

        var builder = new StringBuilder();
        builder.AppendLine($"插件名称：{item.DiscoveredPackage.PackageId}");
        builder.AppendLine($"NuGet 包：{item.PackageDisplay}");
        builder.AppendLine($"包源目录：{item.DiscoveredPackage.PackageSource}");
        builder.AppendLine($"包文件：{item.DiscoveredPackage.PackagePath}");
        builder.AppendLine($"入口程序集：{item.AssemblyFileName}");
        if (item.IsLoaded && item.Handle is not null)
            builder.AppendLine($"安装后程序集路径：{item.Handle.Package.PackagePath}");
        builder.AppendLine($"加载状态：{GetStateText(item)}");

        if (item.IsLoaded)
        {
            builder.AppendLine("加载方式：Dynamic（NuGet 包解析安装 + 可回收加载上下文 + 独立服务容器）");
            builder.AppendLine($"显示名称：{item.Info?.DisplayName ?? "（插件未实现 IPluginInfo）"}");
            builder.AppendLine($"版本：{item.Info?.Version ?? "—"}");
            builder.AppendLine($"说明：{item.Info?.Description ?? "—"}");
        }

        if (!string.IsNullOrEmpty(item.LoadError))
            builder.AppendLine($"最近一次错误：{item.LoadError}");

        _detailTextBox.Text = builder.ToString();
    }

    private void UpdateActionState()
    {
        var item = SelectedItem;
        _loadButton.Enabled = !_busy && item is not null && !item.IsLoaded;
        _unloadButton.Enabled = !_busy && item is not null && item.IsLoaded;
        _browseButton.Enabled = !_busy;
        _refreshButton.Enabled = !_busy;
        _directoryTextBox.Enabled = !_busy;
    }

    private void SetBusy(bool busy, string? statusText)
    {
        _busy = busy;
        if (!string.IsNullOrWhiteSpace(statusText)) _statusLabel.Text = statusText;
        UseWaitCursor = busy;
        UpdateActionState();
    }

    private void SetStatus(string text)
    {
        _statusLabel.Text = text;
    }

    private void AppendLog(string message, bool isError = false, Exception? exception = null)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {(isError ? "错误" : "信息")}：{message}";
        _logTextBox.AppendText(line + Environment.NewLine);

        // 界面日志同步写入 NLog（logs 目录），异常时保留完整堆栈
        if (isError)
            _logger.LogError(exception, "{Message}", message);
        else
            _logger.LogInformation("{Message}", message);
    }

    private static string GetStateText(PluginListItem item)
    {
        if (item.IsLoaded) return "已加载";
        return item.LoadError is not null ? "加载失败" : "未加载";
    }

    private sealed class PluginListItem
    {
        public PluginPackageEntry DiscoveredPackage { get; init; } = new();
        public bool IsDiscovered { get; init; }
        public PluginHandle? Handle { get; set; }
        public IPluginInfo? Info { get; set; }
        public string? LoadError { get; set; }

        public bool IsLoaded => Handle is { IsLoaded: true };
        public string AssemblyFileName
        {
            get
            {
                var package = DiscoveredPackage;
                return string.IsNullOrEmpty(package.EntryAssembly)
                    ? Path.GetFileName(package.PackagePath)
                    : package.EntryAssembly!;
            }
        }
        public string PackageDisplay => string.IsNullOrEmpty(DiscoveredPackage.PackageId)
            ? "—"
            : $"{DiscoveredPackage.PackageId} {DiscoveredPackage.PackageVersion}";
    }
}
