using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace DisplayDeck.Services;

public class AppSettings
{
    public string Language { get; set; } = L10n.DefaultLanguage; // "zh" | "en"
    public string Theme { get; set; } = "system";            // "light" | "dark" | "system"
    public string DisplayMode { get; set; } = "regular";     // "regular" | "minimal"
    public string LaunchScreenMode { get; set; } = "cursor"; // "cursor" | "system" | "monitor"
    public string LaunchMonitorUid { get; set; } = "";       // e.g. monitor device path / UID when LaunchScreenMode == "monitor"
    public uint NextMonitorHotkeyMods { get; set; } = 0x0003; // MOD_ALT (1) | MOD_CONTROL (2) = Ctrl+Alt
    public uint NextMonitorHotkeyVk { get; set; } = 0x27;     // VK_RIGHT (Right Arrow) -> Ctrl+Alt+Right
    public bool MinimizeToTrayOnClose { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = false;
    public bool ReloadColorProfilesOnStartup { get; set; } = false;
    public bool ConfirmDisplaySwitch { get; set; } = true;
    public Dictionary<string, int> PersistedBrightnessCaps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> BrightnessRawModeByUid { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PreferredColorProfilesByUid { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class L10n
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static string SettingsPath => Path.Combine(ProfileStore.DataDir, "settings.json");

    public static string DefaultLanguage =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
            ? "zh"
            : "en";

    public static AppSettings Settings { get; private set; } = new();
    public static string CurrentLang => Settings.Language;
    public static bool IsEnglish => string.Equals(CurrentLang, "en", StringComparison.OrdinalIgnoreCase);

    private static readonly Dictionary<string, (string Zh, string En)> Dict = new()
    {
        ["app.badge"] = ("多屏场景台", "Display Workspace"),
        ["header.versionTip"] = ("查看版本号", "Show version"),
        ["header.refresh"] = ("刷新状态", "Refresh"),
        ["header.log"] = ("日志", "Logs"),
        ["header.langToggle"] = ("EN", "中文"),
        ["header.langTip"] = ("切换为英文界面 (Switch to English)", "Switch to Chinese (切换为中文)"),
        ["header.settingsTip"] = ("打开设置", "Open Settings"),
        ["header.min"] = ("最小化", "Minimize"),
        ["header.max"] = ("最大化 / 还原", "Maximize / Restore"),
        ["header.close"] = ("关闭", "Close"),

        ["nav.workspace"] = ("工作台", "Studio"),
        ["nav.monitors"] = ("屏幕", "Displays"),
        ["nav.tools"] = ("工具", "Tools"),
        ["nav.settings"] = ("设置", "Settings"),

        ["status.loading"] = ("正在读取显示器状态...", "Reading display state..."),
        ["status.active"] = ("当前生效：{0} · {1}Hz{2}", "Active: {0} · {1}Hz{2}"),
        ["status.customLive"] = ("当前布局：{0} 逻辑屏 ({1} 输出) · {2}Hz{3}", "Live: {0} screen(s) ({1} outputs) · {2}Hz{3}"),
        ["status.error"] = ("状态读取异常: {0}", "State error: {0}"),

        ["hero.leftTitle"] = ("一键切换常用场景", "Quick Switch Scenes"),
        ["hero.leftBadge"] = ("置顶 {0}", "{0} Pinned"),
        ["hero.leftSub"] = ("点击下方置顶方案瞬时切换分辨率、排列、镜像与 HDR（可在卡片上置顶任意配置）", "Instantly switch resolution, layout, cloning & HDR with your pinned profiles"),
        ["hero.rightTitle"] = ("保存当前配置", "Capture Layout"),
        ["hero.rightSub"] = ("捕捉此刻的屏幕排列、刷新率、镜像与 HDR 并自定义命名", "Snapshot current arrangement, refresh rate, cloning & HDR"),
        ["hero.rightCta"] = ("＋ 保存并命名当前布局  →", "＋ Save Current Layout  →"),

        ["tab.all"] = ("全部配置 ({0})", "All ({0})"),
        ["tab.custom"] = ("我的配置 ({0})", "My Profiles ({0})"),
        ["tab.preset"] = ("通用预设 ({0})", "System Presets ({0})"),
        ["search.placeholder"] = ("🔍 搜索配置名称...", "🔍 Search profiles..."),

        ["empty.title"] = ("暂无匹配的显示器配置", "No matching display profiles"),
        ["empty.cta"] = ("＋ 保存当前显示器配置", "＋ Save Current Layout"),
        ["footer.hint"] = ("提示：悬停卡片可切换、置顶或更新快照；双击预览区也可直接应用", "Tip: Hover a card to apply, pin, or update snapshot; double-click preview to apply"),
        ["footer.count"] = ("显示 {0} / 共 {1} 项配置", "Showing {0} of {1} profiles"),

        ["card.active"] = ("当前生效", "Active"),
        ["card.preset"] = ("通用预设", "System"),
        ["card.custom"] = ("我的配置", "My Profile"),
        ["card.apply"] = ("立即切换", "Apply"),
        ["card.reapply"] = ("重新应用", "Re-apply"),
        ["card.update"] = ("更新快照", "Update"),
        ["card.pinTip"] = ("置顶到顶部快捷栏", "Pin to Quick Switch bar"),
        ["card.unpinTip"] = ("取消置顶", "Unpin from Quick Switch bar"),
        ["card.deleteTip"] = ("删除此配置", "Delete profile"),
        ["card.renameTip"] = ("重命名 / 编辑备注", "Rename / Edit details"),
        ["card.moreTip"] = ("更多选项", "More options"),
        ["card.edit"] = ("编辑", "Edit"),
        ["card.delete"] = ("删除", "Delete"),
        ["card.updated"] = ("更新于 {0}", "Updated {0}"),
        ["card.inUse"] = ("● 使用中", "● Active"),
        ["card.applyLink"] = ("应用 →", "Apply →"),
        ["card.defaultSub"] = ("点击应用此显示器布局配置", "Click to apply this display layout"),
        ["card.stats"] = ("{0} 屏{1} · {2}Hz{3}", "{0} Display{1} · {2}Hz{3}"),
        ["card.outputs"] = (" ({0}输出)", " ({0} out)"),
        ["card.systemDynamic"] = ("系统通用模式", "Windows Standard"),
        ["card.linkedMedia"] = ("亮度+色彩", "Bright+ICM"),

        ["minimal.addTitle"] = ("保存当前配置", "Save Current Layout"),
        ["minimal.addSub"] = ("点击捕捉并命名新的显示方案", "Capture & name active displays"),
        ["minimal.scrollHint"] = ("使用鼠标滚轮可左右滑动卡片", "Scroll mouse wheel to pan cards"),

        ["preset.extend.name"] = ("扩展全部显示器", "Extend All Displays"),
        ["preset.extend.sub"] = ("通用模式 · 启用所有已连接屏幕为独立扩展桌面", "Universal · Extend desktop across all connected displays"),
        ["preset.primary.name"] = ("仅保留主显示器", "Primary Display Only"),
        ["preset.primary.sub"] = ("通用模式 · 关闭副屏，专注当前主屏（支持高刷/HDR）", "Universal · Keep only primary display active"),
        ["preset.clone.name"] = ("镜像复制显示", "Duplicate Displays"),
        ["preset.clone.sub"] = ("通用模式 · 将相同画面复制到外接显示器或投影", "Universal · Mirror the same image across displays"),

        ["mon.title"] = ("已连接监视器实时状态", "Connected Displays"),
        ["mon.sub"] = ("实时检测显卡通道、分辨率、刷新率与 HDR，支持 DDC/CI 亮度调节与 ICM/ICC 颜色配置加载", "Inspect GPU paths, HDR, hardware DDC/CI brightness, and ICM/ICC color profiles"),
        ["mon.brightness"] = ("硬件亮度", "Brightness"),
        ["mon.brightnessNa"] = ("此设备不支持 DDC/CI 或 WMI 硬件亮度调节", "DDC/CI & WMI brightness unavailable"),
        ["mon.brightnessLoading"] = ("正在读取亮度...", "Reading brightness..."),
        ["mon.wmiTag"] = ("内置屏幕 WMI", "Internal WMI"),
        ["mon.rawModeOn"] = ("1:1 原始映射", "Raw 1:1"),
        ["mon.scaledModeOn"] = ("环境光等比映射", "Ambient Scaled"),
        ["mon.rawModeTip"] = ("点击在「环境光等比映射」与「DDC/CI 1:1 原始值」模式之间切换", "Click to switch between Ambient-Scaled mapping and Raw 1:1 DDC/CI mode"),
        ["mon.colorProfile"] = ("颜色配置 (ICM/ICC)", "Color Profile (ICM/ICC)"),
        ["mon.colorSystemDefault"] = ("系统默认 (sRGB)", "System Default (sRGB)"),
        ["mon.colorLoadBtn"] = ("加载 .icm/.icc", "Load .icm/.icc"),
        ["mon.colorResetBtn"] = ("还原默认", "Reset"),
        ["mon.colorBrowseTitle"] = ("选择 ICM / ICC 颜色配置文件", "Select ICM / ICC Color Profile"),
        ["toast.colorApplied"] = ("已为 {0} 加载颜色配置：{1}", "Applied {1} to {0}"),
        ["toast.colorReset"] = ("已还原 {0} 的默认颜色配置", "Reset color profile for {0}"),
        ["toast.brightnessFail"] = ("设置 {0} 亮度失败（请确认显示器已开启 DDC/CI）", "Failed to set brightness on {0} (check DDC/CI in OSD)"),
        ["mon.rescan"] = ("重新扫描", "Rescan"),
        ["mon.saveNow"] = ("＋ 保存此刻为新配置", "＋ Save as Profile"),
        ["mon.primary"] = ("主屏", "Primary"),
        ["mon.cloned"] = ("复制镜像", "Cloned"),
        ["mon.hdrOn"] = ("HDR 已开", "HDR On"),
        ["mon.alsOn"] = ("自动调光已开", "Auto-Dim On"),
        ["mon.alsOnTip"] = ("检测到显示器硬件环境光传感器（VESA MCCS 0x66）处于开启状态，可能会接管亮度调节", "Hardware ambient light sensor (VESA MCCS 0x66) is enabled on this display"),
        ["mon.brightCapped"] = ("自动调光 · 上限 {0}%", "Auto-Dim · Max {0}%"),
        ["mon.brightCappedTip"] = ("显示器硬件回读上限为 {0}%（可能开启了自动调光/B.I.或图像模式锁定）。滑块已限制在 0–{0}%，点击此标签或「重新扫描」可解除上限限制", "Hardware brightness is capped at {0}% (auto-dim / B.I. or picture mode lock). Slider is clamped to 0–{0}%; click this badge or Rescan to unlock"),
        ["toast.capUnlocked"] = ("已解除 {0} 的亮度上限限制", "Unlocked brightness cap for {0}"),
        ["mon.off"] = ("已关闭", "Disconnected"),
        ["mon.turnHdrOn"] = ("开启 HDR", "Enable HDR"),
        ["mon.turnHdrOff"] = ("关闭 HDR", "Disable HDR"),
        ["mon.detailFmt"] = ("{0} · {1}   |   分辨率：{2}   |   刷新率：{3}   |   坐标：{4}", "{0} · {1}   |   Res: {2}   |   Refresh: {3}   |   Pos: {4}"),
        ["mon.portrait"] = (" (竖屏)", " (Portrait)"),
        ["mon.disconnected"] = ("已断开", "Inactive"),
        ["mon.notEnabled"] = ("未启用", "Disabled"),

        ["tools.pageTitle"] = ("工具箱", "Tools"),
        ["tools.pageSub"] = ("常用配置管理、命令行工具与多屏桌面定制", "Profile utilities, CLI shortcuts, and multi-monitor customization"),
        ["tools.title"] = ("快捷命令与配置管理", "CLI Shortcuts & Profile Management"),
        ["tools.sub"] = ("DisplayDeck 支持无界面命令行静默切换，可绑定全局快捷键、Stream Deck 或桌面快捷方式", "Run DisplayDeck headlessly from shortcuts, hotkeys, or Stream Deck"),
        ["tools.cliHeader"] = ("命令行参数示例", "Command-Line Usage"),
        ["tools.openData"] = ("打开配置目录", "Open Data Folder"),
        ["tools.openDataSub"] = ("在资源管理器中查看配置与设置文件", "Open the folder storing profiles and settings"),
        ["tools.openLog"] = ("查看运行日志", "View Log File"),
        ["tools.openLogSub"] = ("检查切换记录、热键与硬件调试信息", "Inspect switch history and hardware diagnostics"),
        ["tools.export"] = ("导出配置文件", "Export Profiles"),
        ["tools.exportSub"] = ("将当前所有自定义显示方案备份为 JSON", "Back up all custom display profiles to JSON"),
        ["tools.import"] = ("导入配置文件", "Import Profiles"),
        ["tools.importSub"] = ("从已备份的 JSON 文件合并导入方案", "Merge display profiles from a JSON backup"),
        ["tools.createDesktop"] = ("创建桌面快捷方式", "Create Desktop Shortcut"),
        ["tools.createDesktopSub"] = ("在桌面生成 DisplayDeck 启动图标", "Place a DisplayDeck launcher icon on Desktop"),

        ["tools.wallpaper.title"] = ("桌面壁纸设置", "Desktop Wallpaper"),
        ["tools.wallpaper.sub"] = ("按真实多屏布局拖拽上传图片，支持缩放平移、磁吸对齐、目标屏幕实时预览与逐屏应用", "Drag & upload images onto your live multi-monitor layout with zoom, pan, snapping, and real-time screen preview"),
        ["tools.wallpaper.open"] = ("打开设置", "Open Studio"),

        ["tools.align.title"] = ("屏幕对齐标尺", "Screen Alignment Rulers"),
        ["tools.align.sub"] = ("在每块屏幕四边投影极简圆弧刻度尺，输入基准屏 0 刻度对应的目标刻度即可精准消除横竖屏跨屏错位", "Project minimalist curved rulers along all 4 edges of each display to calibrate vertical/horizontal multi-monitor offsets"),
        ["tools.align.open"] = ("开始校准", "Calibrate"),

        ["align.title"] = ("屏幕对齐标尺", "Screen Alignment Rulers"),
        ["align.sub"] = ("右键点击缩略图中的目标屏幕选择基准屏，输入基准屏 0 刻度在目标屏边缘对应的刻度值即可精准对齐", "Right-click a target display to choose a reference screen, then enter the tick on the target screen aligned with the reference's 0 mark"),
        ["align.showRulers"] = ("在所有屏幕上显示四边圆弧标尺", "Show 4-edge arc rulers on all displays"),
        ["align.targetLabel"] = ("待调整的目标屏幕", "Target Display"),
        ["align.refLabel"] = ("基准参考屏幕", "Reference Display"),
        ["align.axisLabel"] = ("校准方向", "Alignment Axis"),
        ["align.axisVertical"] = ("上下对齐（调整垂直高度 Y）", "Vertical (adjust height Y)"),
        ["align.axisHorizontal"] = ("左右对齐（调整水平位置 X）", "Horizontal (adjust offset X)"),
        ["align.tickPromptVert"] = ("基准屏「{0}」的 0 刻度，物理上对应目标屏「{1}」左右标尺上的刻度值：", "Tick on \"{1}\" (left/right ruler) physically aligned with \"{0}\"'s 0 mark:"),
        ["align.tickPromptHoriz"] = ("基准屏「{0}」的 0 刻度，物理上对应目标屏「{1}」上下标尺上的刻度值：", "Tick on \"{1}\" (top/bottom ruler) physically aligned with \"{0}\"'s 0 mark:"),
        ["align.tickHint"] = ("范围 -50 ~ +50（中心为 0，上/右为正，下/左为负）；长按屏幕标尺可进入 0.1 精确对齐并松手自动填入", "Range -50 to +50 (center 0, up/right +, down/left -); press & hold a screen ruler for 0.1 precision align & auto-fill"),
        ["align.menuAlignToPrimary"] = ("基于 {0}（主屏）调整位置", "Align relative to {0} (Primary)"),
        ["align.menuAlignToOther"] = ("基于 {0} 调整位置", "Align relative to {0}"),
        ["align.previewDelta"] = ("预计坐标：({0}, {1}) → ({2}, {3})  ·  偏移 {4}{5} px", "Position: ({0}, {1}) → ({2}, {3})  ·  Delta {4}{5} px"),
        ["align.needTwo"] = ("当前仅检测到 1 块活动显示器，多屏拼接时可使用此对齐工具。", "Only 1 active display detected. Connect 2+ displays to calibrate alignment."),
        ["align.invalidTick"] = ("请输入 -50 到 +50 之间的有效刻度数字。", "Please enter a valid number between -50 and +50."),
        ["align.reset"] = ("还原初始位置", "Reset Original"),
        ["align.apply"] = ("应用对齐位置", "Apply Position"),
        ["align.appliedToast"] = ("已更新「{0}」的屏幕对齐位置", "Updated display alignment for \"{0}\""),
        ["align.resetToast"] = ("已还原打开前的屏幕位置", "Restored original display positions"),
        ["align.applyError"] = ("应用屏幕位置失败：{0}", "Failed to apply display position: {0}"),

        ["wp.title"] = ("桌面壁纸设置", "Desktop Wallpaper Studio"),
        ["wp.sub"] = ("自动载入各屏当前壁纸；支持拖入多图、跨屏延伸与图层前后覆盖顺序调节，拖拽角标缩放、拖拽画面平移", "Auto-loads current wallpapers; supports multi-layer stacking, cross-screen spanning, corner scaling & panning"),
        ["wp.snapCheck"] = ("自动吸附（角落 / 中心 / 二分点）", "Magnetic snap (corners / center / midpoints)"),
        ["wp.crossScreenCheck"] = ("允许此图层跨屏显示（延伸至相邻屏幕）", "Allow this layer to span across monitors"),
        ["wp.crossScreenShort"] = ("跨屏", "Span"),
        ["wp.crossScreenTip"] = ("切换此图层是否允许跨越多个屏幕显示", "Toggle whether this layer spans across neighboring displays"),
        ["wp.singleScreenMenu"] = ("仅限所属屏幕显示", "Clip to Owner Screen Only"),
        ["wp.crossScreenMenu"] = ("允许跨屏延伸显示", "Allow Cross-Screen Span"),
        ["wp.livePreviewCheck"] = ("在目标屏幕实时显示预览", "Live preview on target screen"),
        ["wp.livePreviewTarget"] = ("实时预览：{0}", "Live preview: {0}"),
        ["wp.liveOverlayBadge"] = ("DisplayDeck 壁纸实时预览", "DisplayDeck Live Wallpaper Preview"),
        ["wp.upload"] = ("上传图片...", "Upload Image..."),
        ["wp.replaceImg"] = ("替换此屏壁纸...", "Replace Monitor Wallpaper..."),
        ["wp.addLayer"] = ("+ 新图层", "+ Layer"),
        ["wp.addLayerMenu"] = ("作为新图层添加图片...", "Add Image as New Layer..."),
        ["wp.fitCover"] = ("填满屏幕", "Fill (Cover)"),
        ["wp.fitContain"] = ("完整适应", "Fit (Contain)"),
        ["wp.clearMon"] = ("删除此图层", "Delete Layer"),
        ["wp.clearAll"] = ("清空全部", "Clear All"),
        ["wp.reloadCurrent"] = ("载入当前壁纸", "Load Current"),
        ["wp.layersHeader"] = ("图层顺序 ({0})", "Layers ({0})"),
        ["wp.layersOrderHint"] = ("上方覆盖下方", "Top covers bottom"),
        ["wp.layersEmpty"] = ("暂无图层，拖入或上传图片开始排版", "No layers yet. Drop or upload an image."),
        ["wp.loadingCurrent"] = ("正在读取各屏幕当前壁纸...", "Loading current wallpapers..."),
        ["wp.currentTag"] = ("屏 {0} · 当前壁纸", "Display {0} · Current"),
        ["wp.currentSpanTag"] = ("全部屏幕 · 当前跨屏壁纸", "All Displays · Current Span"),
        ["wp.screenTag"] = ("屏 {0}", "Display {0}"),
        ["wp.spanScreensTag"] = ("跨屏 · 屏 {0}", "Span · {0}"),
        ["wp.spanUnusedTag"] = ("跨屏", "Span"),
        ["wp.moveUpTip"] = ("上移一层（更靠前覆盖）", "Move Up (Bring Forward)"),
        ["wp.moveDownTip"] = ("下移一层（更靠后被覆盖）", "Move Down (Send Backward)"),
        ["wp.moveUpMenu"] = ("上移一层", "Bring Forward"),
        ["wp.moveDownMenu"] = ("下移一层", "Send Backward"),
        ["wp.moveTopMenu"] = ("置于顶层（最前）", "Bring to Front"),
        ["wp.moveBottomMenu"] = ("置于底层（最后）", "Send to Back"),
        ["wp.deleteLayerTip"] = ("删除该图层", "Delete layer"),
        ["wp.apply"] = ("应用壁纸", "Apply Wallpaper"),
        ["wp.close"] = ("关闭", "Close"),
        ["wp.dropHint"] = ("拖入图片或右键上传", "Drop image or right-click"),
        ["wp.selectedMon"] = ("当前目标：{0} ({1}×{2})", "Target: {0} ({1}×{2})"),
        ["wp.noImageHint"] = ("右键点击屏幕或拖入图片，支持跨屏延伸与图层排序", "Right-click a screen or drop images; supports cross-screen & layer order"),
        ["wp.browseTitle"] = ("选择壁纸图片", "Select Wallpaper Image"),
        ["wp.appliedToast"] = ("已为 {0} 块屏幕应用新壁纸", "Applied wallpaper to {0} display(s)"),
        ["wp.applyError"] = ("应用壁纸失败：{0}", "Failed to apply wallpaper: {0}"),
        ["wp.invalidImage"] = ("无法读取该图片文件：{0}", "Could not load image file: {0}"),

        ["set.title"] = ("设置", "Settings"),
        ["set.sub"] = ("自定义外观主题、极简视图、启动屏幕与全局快捷键", "Customize appearance, display mode, launch monitor, and hotkeys"),
        ["set.back"] = ("← 返回极简视图", "← Back to Minimal View"),
        ["set.sec.appearance"] = ("外观", "Appearance"),
        ["set.theme.label"] = ("主题配色", "Theme"),
        ["set.theme.sub"] = ("选择深色、浅色或自动跟随 Windows 系统主题", "Choose Light, Dark, or follow Windows system theme"),
        ["set.theme.light"] = ("浅色", "Light"),
        ["set.theme.dark"] = ("深色", "Dark"),
        ["set.theme.system"] = ("跟随系统", "System"),
        ["set.mode.label"] = ("显示模式", "Display Mode"),
        ["set.mode.sub"] = ("常规模式展示完整工作台；极简模式仅保留竖排「我的配置」与新增卡片", "Standard shows the full workspace; Minimal shows vertical My Profiles cards with smooth horizontal scroll"),
        ["set.mode.regular"] = ("常规模式", "Standard"),
        ["set.mode.minimal"] = ("极简模式", "Minimal"),

        ["set.sec.general"] = ("通用", "General"),
        ["set.launch.label"] = ("打开软件时显示在", "Launch Display"),
        ["set.launch.sub"] = ("指定启动时窗口居中显示的屏幕；所选屏幕不可用时自动跟随系统", "Choose which monitor centers the window on startup (falls back to System if unavailable)"),
        ["set.launch.cursor"] = ("鼠标所在屏幕", "Follow Cursor"),
        ["set.launch.system"] = ("跟随系统", "Follow System"),
        ["set.launch.screenFmt"] = ("屏幕 {0} · {1}", "Display {0} · {1}"),
        ["set.launch.savedUnavailable"] = ("已保存屏幕（当前未连接 · 将跟随系统）", "Saved Display (Unavailable · Fallback to System)"),
        ["set.tray.label"] = ("关闭窗口时最小化到系统托盘", "Minimize to System Tray on Close"),
        ["set.tray.sub"] = ("点击右上角关闭按钮后在后台托盘驻留，随时右键一键切换配置或响应全局快捷键", "Keep DisplayDeck in the system tray for 1-click menu switching and global hotkeys"),
        ["set.startup.label"] = ("开机自动启动", "Launch at Windows Startup"),
        ["set.startup.sub"] = ("登录 Windows 时自动在后台托盘静默启动 DisplayDeck（仅建议在颜色配置文件频繁回退回系统默认时开启）", "Start DisplayDeck silently in the system tray when signing in to Windows (recommended only if color profiles frequently reset to system default)"),
        ["set.startupReloadColor.label"] = ("每次启动时重新加载颜色配置文件", "Reload color profiles on every startup"),
        ["set.startupReloadColor.sub"] = ("启动时自动重新应用各屏幕的 ICM / ICC 颜色配置文件与校色表（LUT），防止系统重启后回退回默认色彩", "Automatically re-apply each display's ICM / ICC color profile and calibration LUT on launch to prevent Windows from reverting to default colors"),
        ["set.confirm.label"] = ("切换后 15 秒安全确认与自动回滚", "15-Second Switch Confirmation & Auto-Rollback"),
        ["set.confirm.sub"] = ("应用新布局后弹出倒计时确认窗口；若异常黑屏或未确认，15 秒后自动恢复上一个布局", "Show a 15s confirmation countdown after switching; reverts automatically if unconfirmed"),
        ["set.toggle.on"] = ("已开启", "On"),
        ["set.toggle.off"] = ("已关闭", "Off"),

        ["set.sec.shortcuts"] = ("快捷键", "Shortcuts"),
        ["set.hk.nextLabel"] = ("将窗口移动到下一个显示器", "Move Window to Next Display"),
        ["set.hk.nextSub"] = ("点击右侧输入框并按下组合键进行录制（程序运行时全局生效）", "Click the box and press a key combination (works globally while DisplayDeck is running)"),
        ["set.hk.profilesLabel"] = ("配置独立全局快捷键", "Per-Profile Global Hotkeys"),
        ["set.hk.profilesSub"] = ("可在「保存配置」或卡片右上角 ✎ 编辑中为任意自定义配置绑定独立全局快捷键（如 Ctrl + Alt + 1）", "Bind an independent global hotkey (e.g. Ctrl + Alt + 1) to any custom profile in Save / Edit"),
        ["set.hk.profilesEmpty"] = ("尚未为任何自定义配置绑定快捷键", "No custom profile hotkeys bound yet"),
        ["set.hk.recording"] = ("请按下快捷键组合...", "Press shortcut keys..."),
        ["set.hk.none"] = ("未设置", "None"),
        ["set.hk.reset"] = ("恢复默认", "Reset"),
        ["set.hk.clear"] = ("清除", "Clear"),
        ["set.hk.test"] = ("立即测试", "Test Now"),

        ["dlg.saveTitle"] = ("保存当前显示器配置", "Save Current Display Layout"),
        ["dlg.editTitle"] = ("编辑配置名称与备注", "Edit Profile Details"),
        ["dlg.nameLabel"] = ("配置名称 *", "Profile Name *"),
        ["dlg.subLabel"] = ("场景备注（可选）", "Description (Optional)"),
        ["dlg.accentLabel"] = ("卡片色标", "Card Accent"),
        ["dlg.pinCheck"] = ("同时置顶到顶部快捷切换栏", "Pin to top Quick Switch banner"),
        ["dlg.includeBrightColor"] = ("同时保存并联动各屏幕亮度与 ICM/ICC 颜色配置", "Also capture & restore per-monitor brightness & ICM/ICC color profiles"),
        ["dlg.hotkeyLabel"] = ("全局切换快捷键（可选）", "Global Switch Hotkey (Optional)"),
        ["dlg.hotkeyHint"] = ("点击录制组合键，如 Ctrl + Alt + 1", "Click to record, e.g. Ctrl + Alt + 1"),
        ["dlg.cancel"] = ("取消", "Cancel"),
        ["dlg.save"] = ("保存配置", "Save Profile"),
        ["dlg.saveEdit"] = ("保存修改", "Save Changes"),
        ["dlg.nameRequired"] = ("请先输入配置名称。", "Please enter a profile name."),
        ["dlg.indigo"] = ("靛蓝", "Indigo"),
        ["dlg.blue"] = ("晴空蓝", "Sky"),
        ["dlg.purple"] = ("电光紫", "Violet"),
        ["dlg.emerald"] = ("翡翠绿", "Emerald"),

        ["toast.refreshed"] = ("已刷新显示器实时状态", "Display state refreshed"),
        ["toast.applied"] = ("已切换到「{0}」", "Switched to \"{0}\""),
        ["toast.saved"] = ("已保存配置「{0}」", "Saved profile \"{0}\""),
        ["toast.updated"] = ("已更新「{0}」的布局快照", "Updated snapshot for \"{0}\""),
        ["toast.renamed"] = ("已保存对「{0}」的修改", "Updated \"{0}\""),
        ["toast.deleted"] = ("已删除配置「{0}」", "Deleted \"{0}\""),
        ["toast.pinned"] = ("已置顶「{0}」到顶部快捷栏", "Pinned \"{0}\" to Quick Switch"),
        ["toast.unpinned"] = ("已取消置顶「{0}」", "Unpinned \"{0}\""),
        ["toast.pinLimit"] = ("顶部快捷栏最多置顶 3 个方案，请先取消一个置顶", "Up to 3 profiles can be pinned. Unpin one first."),
        ["toast.exported"] = ("配置已导出到 {0}", "Exported profiles to {0}"),
        ["toast.imported"] = ("已导入 {0} 项自定义配置", "Imported {0} custom profile(s)"),
        ["toast.shortcutOk"] = ("已在桌面创建 DisplayDeck 快捷方式", "Created DisplayDeck shortcut on Desktop"),
        ["toast.hdrOk"] = ("{0} HDR 已{1}", "{0} HDR {1}"),
        ["toast.hdrFail"] = ("切换 HDR 失败", "Failed to toggle HDR"),
        ["toast.hotkeySaved"] = ("快捷键已更新为 {0}", "Shortcut updated to {0}"),
        ["toast.hotkeyConflict"] = ("全局快捷键 {0} 可能被其他软件占用（窗口内仍可用）", "Global hotkey {0} is in use by another app (still works in-window)"),
        ["toast.hotkeyNeedModifier"] = ("全局快捷键需包含 Ctrl、Alt、Shift 或 Win 修饰键（F1–F24 除外）", "Global shortcuts require Ctrl, Alt, Shift, or Win (except F1–F24)"),
        ["toast.hotkeyDup"] = ("快捷键 {0} 已绑定给「{1}」，请更换组合键", "Shortcut {0} is already assigned to \"{1}\""),
        ["toast.movedMonitor"] = ("窗口已移动到显示器 {0}", "Moved window to Display {0}"),
        ["toast.singleMonitor"] = ("当前仅检测到 1 个活动显示器", "Only 1 active display detected"),
        ["confirm.update"] = ("确定用当前正在显示的桌面布局覆盖更新「{0}」的快照吗？", "Overwrite \"{0}\" with the current active display layout?"),
        ["confirm.updateTitle"] = ("更新配置快照", "Update Profile Snapshot"),
        ["confirm.updateBtn"] = ("覆盖更新", "Update"),
        ["confirm.delete"] = ("确定删除配置「{0}」吗？此操作无法撤销。", "Delete profile \"{0}\"? This cannot be undone."),
        ["confirm.deleteTitle"] = ("删除配置", "Delete Profile"),
        ["confirm.deleteBtn"] = ("确认删除", "Delete"),
        ["dlg.ok"] = ("确定", "OK"),
        ["dlg.errorTitle"] = ("操作失败", "Operation Failed"),
        ["dlg.infoTitle"] = ("提示", "Notice"),

        ["confirmSwitch.title"] = ("保留新的显示器配置？", "Keep these display settings?"),
        ["confirmSwitch.sub"] = ("已切换到「{0}」。如画面异常或无法显示，倒计时结束后将自动还原切换前的布局。", "Switched to \"{0}\". If your screen looks wrong or blank, DisplayDeck will automatically revert when the countdown ends."),
        ["confirmSwitch.countdown"] = ("将在 {0} 秒后自动还原", "Reverting automatically in {0}s"),
        ["confirmSwitch.keep"] = ("保留更改", "Keep Changes"),
        ["confirmSwitch.revert"] = ("立即还原 (Esc)", "Revert Now (Esc)"),

        ["tray.myProfiles"] = ("我的配置", "My Profiles"),
        ["tray.show"] = ("打开 DisplayDeck", "Open DisplayDeck"),
        ["tray.presets"] = ("通用系统预设", "System Presets"),
        ["tray.noProfiles"] = ("（暂无我的配置）", "(No custom profiles yet)"),
        ["tray.exit"] = ("退出 DisplayDeck", "Exit DisplayDeck"),
        ["tray.minimizedTip"] = ("DisplayDeck 已最小化到系统托盘，右键图标可一键切换配置", "DisplayDeck is running in the system tray. Right-click to switch profiles."),

        ["toast.reverted"] = ("已自动还原切换前的显示器配置", "Reverted to previous display layout"),
        ["toast.hotplugRefreshed"] = ("检测到显示器拓扑变化，已自动刷新状态", "Display change detected — state refreshed"),
        ["toast.profileHotkeyConflict"] = ("配置「{0}」的全局快捷键 {1} 被其他软件占用", "Global hotkey {1} for \"{0}\" is in use by another app"),
        ["toast.startupOn"] = ("已开启开机自动启动（后台托盘驻留）", "Launch at startup enabled (minimized to tray)"),
        ["toast.startupOff"] = ("已关闭开机自动启动", "Launch at startup disabled"),
        ["toast.startupReloadColorOn"] = ("已开启启动时自动重新加载 ICM / ICC 颜色配置", "Auto-reload ICM / ICC color profiles on startup enabled"),
        ["toast.startupReloadColorOff"] = ("已关闭启动时自动重新加载颜色配置", "Auto-reload color profiles on startup disabled"),
        ["toast.brightColorApplied"] = ("已同步恢复亮度与 ICM 颜色配置", "Restored saved brightness & ICM color profiles"),
    };

    public static void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(ProfileStore.ReadSnapshot(SettingsPath), JsonOpts);
                if (s != null)
                {
                    s.Language ??= DefaultLanguage;
                    s.Theme ??= "system";
                    s.DisplayMode ??= "regular";
                    s.LaunchScreenMode ??= "cursor";
                    s.LaunchMonitorUid ??= "";
                    s.PersistedBrightnessCaps = s.PersistedBrightnessCaps != null
                        ? new Dictionary<string, int>(s.PersistedBrightnessCaps, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    s.BrightnessRawModeByUid = s.BrightnessRawModeByUid != null
                        ? new Dictionary<string, bool>(s.BrightnessRawModeByUid, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    s.PreferredColorProfilesByUid = s.PreferredColorProfilesByUid != null
                        ? new Dictionary<string, string>(s.PreferredColorProfilesByUid, StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    Settings = s;
                }
            }
        }
        catch (JsonException ex)
        {
            string? backup = ProfileStore.BackupCorruptFile(SettingsPath);
            if (backup == null) throw new IOException($"Cannot preserve {SettingsPath}", ex);
            ProfileStore.Log($"Failed to load settings.json: {ex.Message}" +
                (backup != null ? $" — original preserved as {Path.GetFileName(backup)}" : ""));
        }

        // Apply setup's choice once. Later settings changes take precedence.
        string pending = Path.Combine(ProfileStore.DataDir, "DisplayDeck.initial-mode");
        if (File.Exists(pending))
        {
            var mode = ProfileStore.ReadSnapshot(pending).Trim();
            if (mode is "regular" or "minimal")
            {
                Settings.DisplayMode = mode;
                ProfileStore.WriteAllTextAtomic(SettingsPath, JsonSerializer.Serialize(Settings, JsonOpts));
                File.Delete(pending);
            }
        }
    }

    public static void ToggleLanguage()
    {
        Settings.Language = IsEnglish ? "zh" : "en";
        Save();
    }

    internal static Func<Exception, bool>? RetrySave { get; set; }

    public static bool Save()
    {
        do
        {
            try
            {
                ProfileStore.WriteAllTextAtomic(SettingsPath, JsonSerializer.Serialize(Settings, JsonOpts));
                return true;
            }
            catch (Exception ex)
            {
                ProfileStore.Log($"Failed to save settings.json: {ex.Message}");
                if (RetrySave?.Invoke(ex) != true) return false;
            }
        } while (true);
    }

    public static string T(string key)
    {
        if (Dict.TryGetValue(key, out var pair))
            return IsEnglish ? pair.En : pair.Zh;
        return key;
    }

    public static string F(string key, params object[] args) => string.Format(T(key), args);
}
