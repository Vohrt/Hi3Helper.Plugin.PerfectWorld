using System;
using System.Globalization;
using Hi3Helper.Plugin.Core;

namespace Hi3Helper.PerfectWorld.Core.Localization;

/// <summary>Supported UI languages for Perfect World plugins (zero-reflection, NativeAOT safe).</summary>
public enum PerfectWorldLang
{
    ZhCn,
    ZhTw,
    EnUs,
    JaJp,
    KoKr
}

/// <summary>
///     Compile-time 5-language localization catalog (<c>zh-CN</c>, <c>zh-TW</c>, <c>en-US</c>, <c>ja-JP</c>,
///     <c>ko-KR</c>) driven directly by the host's <see cref="SharedStatic.PluginLocaleCode"/>. Uses static switch
///     dispatch instead of <c>.resx</c> / <c>ResourceManager</c> so single-file <c>NoReflection</c> NativeAOT builds
///     never lose translations or emit satellite DLLs.
/// </summary>
public static class PerfectWorldLocalization
{
    /// <summary>Resolves the active <see cref="PerfectWorldLang"/> from <see cref="SharedStatic.PluginLocaleCode"/>.</summary>
    public static PerfectWorldLang ResolveLanguage(string? locale = null)
    {
        string raw = (locale ?? SharedStatic.PluginLocaleCode ?? string.Empty).Trim().Replace('_', '-');
        if (string.IsNullOrEmpty(raw)) return PerfectWorldLang.EnUs;

        string lower = raw.ToLowerInvariant();
        if (lower == "zh" || lower.StartsWith("zh-", StringComparison.Ordinal))
        {
            if (lower.Contains("hant", StringComparison.Ordinal) ||
                lower is "zh-tw" or "zh-hk" or "zh-mo")
                return PerfectWorldLang.ZhTw;
            return PerfectWorldLang.ZhCn;
        }

        if (lower == "ja" || lower.StartsWith("ja-", StringComparison.Ordinal))
            return PerfectWorldLang.JaJp;

        if (lower == "ko" || lower.StartsWith("ko-", StringComparison.Ordinal))
            return PerfectWorldLang.KoKr;

        return PerfectWorldLang.EnUs;
    }

    /// <summary>Maps a Collapse locale code to the NTE Global launcher artwork language segment.</summary>
    public static string ResolveGlobalNteLanguageCode(string? locale = null)
    {
        string raw = (locale ?? SharedStatic.PluginLocaleCode ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();
        if (raw == "zh" || raw.StartsWith("zh-", StringComparison.Ordinal))
        {
            return raw.Contains("hant", StringComparison.Ordinal) || raw is "zh-tw" or "zh-hk" or "zh-mo"
                ? "zh-tw"
                : "zh-cn";
        }

        int dash = raw.IndexOf('-');
        string primary = dash > 0 ? raw[..dash] : raw;
        return primary is "en" or "ja" or "ko" or "de" or "fr" or "ru" or "es" ? primary : "en";
    }

    /// <summary>Maps a Collapse locale code to the NTE Global launcher HTML suffix (<c>launcher_ob2_{suffix}.html</c>).</summary>
    public static string ResolveGlobalNtePageSuffix(string? locale = null) =>
        ResolveGlobalNteLanguageCode(locale) switch
        {
            "zh-cn" => "cn",
            "zh-tw" => "tc",
            "ja"    => "jp",
            "ko"    => "kr",
            var l   => l
        };

    /// <summary>Maps a Collapse locale code to the ToF Global PC news JS variable prefix (<c>{prefix}news_dataJson_pc</c>).</summary>
    public static string ResolveGlobalTofNewsPrefix(string? locale = null) =>
        ResolveGlobalNteLanguageCode(locale) switch
        {
            "zh-cn" or "zh-tw" => "cn",
            "ja"               => "jp",
            "ko"               => "kr",
            "de"               => "de",
            "fr"               => "fr",
            _                  => "enus"
        };

    /// <summary>Maps a Collapse locale code to the ToF Global banner JS variable prefix (<c>{prefix}news_data</c>).</summary>
    public static string ResolveGlobalTofBannerPrefix(string? locale = null) =>
        ResolveGlobalNteLanguageCode(locale) switch
        {
            "zh-cn" or "zh-tw" => "cn",
            "ja"               => "jp",
            "ko"               => "kr",
            "de"               => "de",
            "fr"               => "fr",
            _                  => "eneu"
        };

    /// <summary>Maps a Collapse locale code to the ToF Global <c>publicDown.js linkdata</c> language key.</summary>
    public static string ResolveGlobalTofLinkDataLang(string? locale = null) =>
        ResolveGlobalNteLanguageCode(locale) switch
        {
            "zh-cn" or "zh-tw" => "zh",
            "ja"               => "ja",
            "ko"               => "ko",
            "de"               => "de",
            "fr"               => "fr",
            _                  => "en"
        };

    public static string Get(string key, string? locale = null)
    {
        PerfectWorldLang lang = ResolveLanguage(locale);
        return key switch
        {
            // ---- Settings Page & Appearance ----
            "Settings.PageTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "Perfect World 插件设置",
                PerfectWorldLang.ZhTw => "Perfect World 外掛設定",
                PerfectWorldLang.JaJp => "Perfect World プラグイン設定",
                PerfectWorldLang.KoKr => "Perfect World 플러그인 설정",
                _                     => "Perfect World Plugin Settings"
            },
            "Settings.AppearanceSection" => lang switch
            {
                PerfectWorldLang.ZhCn => "外观与背景",
                PerfectWorldLang.ZhTw => "外觀與背景",
                PerfectWorldLang.JaJp => "外観と背景",
                PerfectWorldLang.KoKr => "외관 및 배경",
                _                     => "Appearance & Background"
            },
            "Settings.AppearanceDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "控制主页视频背景、叠加层总开关与合成画布分辨率（修改后重新进入游戏页生效）。",
                PerfectWorldLang.ZhTw => "控制主頁影片背景、疊加層總開關與合成畫布解析度（修改後重新進入遊戲頁生效）。",
                PerfectWorldLang.JaJp => "ホーム画面の動画背景、オーバーレイ全体設定、合成キャンバス解像度を調整します（ページ再読み込みで反映）。",
                PerfectWorldLang.KoKr => "홈 화면 동영상 배경, 오버레이 표시 및 합성 캔버스 해상도를 설정합니다 (게임 페이지 재진입 시 적용).",
                _                     => "Control home video background, overlay master switch, and composite canvas dimensions (re-enter the game page to apply)."
            },
            "Settings.DynamicVideoTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "动态视频背景",
                PerfectWorldLang.ZhTw => "動態影片背景",
                PerfectWorldLang.JaJp => "動的動画背景",
                PerfectWorldLang.KoKr => "동적 동영상 배경",
                _                     => "Dynamic Video Background"
            },
            "Settings.DynamicVideoDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "开启后优先展示启动器动态视频背景；关闭后默认显示静态背景图。",
                PerfectWorldLang.ZhTw => "開啟後優先展示啟動器動態影片背景；關閉後預設顯示靜態背景圖。",
                PerfectWorldLang.JaJp => "有効時はランチャーの動画背景を優先表示し、無効時は静止画背景を表示します。",
                PerfectWorldLang.KoKr => "활성화하면 런처 동영상 배경을 우선 표시하고, 비활성화하면 정적 배경 이미지를 표시합니다.",
                _                     => "Prefer the animated launcher video background when enabled; otherwise display the static background image."
            },
            "Settings.OverlayEnabledTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "启用装饰叠加层",
                PerfectWorldLang.ZhTw => "啟用裝飾疊加層",
                PerfectWorldLang.JaJp => "装飾オーバーレイを有効化",
                PerfectWorldLang.KoKr => "장식 오버레이 활성화",
                _                     => "Enable Decorative Overlay"
            },
            "Settings.OverlayEnabledDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "在主页背景上合成展示版本标语或自定义透明 Logo 图层。",
                PerfectWorldLang.ZhTw => "在主頁背景上合成展示版本標語或自訂透明 Logo 圖層。",
                PerfectWorldLang.JaJp => "背景の上にバージョンスローガンやカスタム透過ロゴを合成表示します。",
                PerfectWorldLang.KoKr => "배경 위에 버전 슬로건 또는 사용자 지정 투명 로고 레이어를 합성해 표시합니다.",
                _                     => "Composite version slogan and/or custom transparent logo overlays on top of the home background."
            },
            "Settings.CanvasWidthTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "叠加层画布宽度 (px)",
                PerfectWorldLang.ZhTw => "疊加層畫布寬度 (px)",
                PerfectWorldLang.JaJp => "オーバーレイ キャンバス幅 (px)",
                PerfectWorldLang.KoKr => "오버레이 캔버스 너비 (px)",
                _                     => "Overlay Canvas Width (px)"
            },
            "Settings.CanvasHeightTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "叠加层画布高度 (px)",
                PerfectWorldLang.ZhTw => "疊加層畫布高度 (px)",
                PerfectWorldLang.JaJp => "オーバーレイ キャンバス高さ (px)",
                PerfectWorldLang.KoKr => "오버레이 캔버스 높이 (px)",
                _                     => "Overlay Canvas Height (px)"
            },
            "Settings.SloganSection" => lang switch
            {
                PerfectWorldLang.ZhCn => "版本标语装饰层 (Slogan)",
                PerfectWorldLang.ZhTw => "版本標語裝飾層 (Slogan)",
                PerfectWorldLang.JaJp => "バージョンスローガン装飾 (Slogan)",
                PerfectWorldLang.KoKr => "버전 슬로건 오버레이 (Slogan)",
                _                     => "Version Slogan Overlay"
            },
            "Settings.SloganSectionDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "微调官方版本标语的位置、大小、透明度，或替换为自定义 PNG 图片。",
                PerfectWorldLang.ZhTw => "微調官方版本標語的位置、大小、透明度，或替換為自訂 PNG 圖片。",
                PerfectWorldLang.JaJp => "公式バージョンスローガンの位置・サイズ・不透明度を調整、または任意の PNG に差し替えます。",
                PerfectWorldLang.KoKr => "공식 버전 슬로건의 위치, 크기, 투명도를 미세 조정하거나 사용자 지정 PNG로 교체합니다.",
                _                     => "Fine-tune the official version slogan position, size, opacity, or replace it with a custom PNG."
            },
            "Settings.LogoSection" => lang switch
            {
                PerfectWorldLang.ZhCn => "自定义 Logo 装饰层 (Logo)",
                PerfectWorldLang.ZhTw => "自訂 Logo 裝飾層 (Logo)",
                PerfectWorldLang.JaJp => "カスタムロゴ装飾 (Logo)",
                PerfectWorldLang.KoKr => "사용자 지정 로고 오버레이 (Logo)",
                _                     => "Custom Logo Overlay"
            },
            "Settings.LogoSectionDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "可选附加第二张透明 PNG 装饰图（本地绝对路径或 HTTPS PNG 链接）。",
                PerfectWorldLang.ZhTw => "可選附加第二張透明 PNG 裝飾圖（本機絕對路徑或 HTTPS PNG 連結）。",
                PerfectWorldLang.JaJp => "追加の透過 PNG オーバーレイ（ローカル絶対パスまたは HTTPS PNG URL）を重ねられます。",
                PerfectWorldLang.KoKr => "추가 투명 PNG 오버레이(로컬 절대 경로 또는 HTTPS PNG URL)를 겹쳐 표시할 수 있습니다.",
                _                     => "Optionally composite a second transparent PNG layer from a local path or HTTPS PNG URL."
            },
            "Settings.ElementEnabled" => lang switch
            {
                PerfectWorldLang.ZhCn => "显示该图层",
                PerfectWorldLang.ZhTw => "顯示該圖層",
                PerfectWorldLang.JaJp => "このレイヤーを表示",
                PerfectWorldLang.KoKr => "이 레이어 표시",
                _                     => "Show Layer"
            },
            "Settings.ElementSource" => lang switch
            {
                PerfectWorldLang.ZhCn => "图片来源",
                PerfectWorldLang.ZhTw => "圖片來源",
                PerfectWorldLang.JaJp => "画像ソース",
                PerfectWorldLang.KoKr => "이미지 소스",
                _                     => "Image Source"
            },
            "Settings.ElementSourceDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "填写 builtin 使用内置官方标语，或填写本地 PNG 绝对路径 / https:// PNG 链接。",
                PerfectWorldLang.ZhTw => "填寫 builtin 使用內建官方標語，或填寫本機 PNG 絕對路徑 / https:// PNG 連結。",
                PerfectWorldLang.JaJp => "builtin で公式内蔵アートワークを使用。ローカル PNG パスまたは https:// URL も指定可能です。",
                PerfectWorldLang.KoKr => "builtin 입력 시 내장 공식 아트워크 사용, 또는 로컬 PNG 절대 경로 / https:// PNG URL 지정 가능.",
                _                     => "Use 'builtin' for official artwork, or specify a local absolute PNG path or https:// PNG URL."
            },
            "Settings.ElementX" => lang switch
            {
                PerfectWorldLang.ZhCn => "水平位置 X (px)",
                PerfectWorldLang.ZhTw => "水平位置 X (px)",
                PerfectWorldLang.JaJp => "X 座標 (px)",
                PerfectWorldLang.KoKr => "가로 위치 X (px)",
                _                     => "Horizontal Position X (px)"
            },
            "Settings.ElementY" => lang switch
            {
                PerfectWorldLang.ZhCn => "垂直位置 Y (px)",
                PerfectWorldLang.ZhTw => "垂直位置 Y (px)",
                PerfectWorldLang.JaJp => "Y 座標 (px)",
                PerfectWorldLang.KoKr => "세로 위치 Y (px)",
                _                     => "Vertical Position Y (px)"
            },
            "Settings.ElementWidth" => lang switch
            {
                PerfectWorldLang.ZhCn => "绘制宽度 (px)",
                PerfectWorldLang.ZhTw => "繪製寬度 (px)",
                PerfectWorldLang.JaJp => "描画幅 (px)",
                PerfectWorldLang.KoKr => "너비 (px)",
                _                     => "Draw Width (px)"
            },
            "Settings.ElementHeight" => lang switch
            {
                PerfectWorldLang.ZhCn => "绘制高度 (px)",
                PerfectWorldLang.ZhTw => "繪製高度 (px)",
                PerfectWorldLang.JaJp => "描画高さ (px)",
                PerfectWorldLang.KoKr => "높이 (px)",
                _                     => "Draw Height (px)"
            },
            "Settings.ElementOpacity" => lang switch
            {
                PerfectWorldLang.ZhCn => "不透明度",
                PerfectWorldLang.ZhTw => "不透明度",
                PerfectWorldLang.JaJp => "不透明度",
                PerfectWorldLang.KoKr => "불투명도",
                _                     => "Opacity"
            },

            // ---- Launch & Runtime ----
            "Settings.LaunchSection" => lang switch
            {
                PerfectWorldLang.ZhCn => "启动与运行",
                PerfectWorldLang.ZhTw => "啟動與執行",
                PerfectWorldLang.JaJp => "起動と実行",
                PerfectWorldLang.KoKr => "실행 및 런타임",
                _                     => "Launch & Runtime"
            },
            "Settings.LaunchDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "自定义官方启动器驱动模式与客户端渲染参数。",
                PerfectWorldLang.ZhTw => "自訂官方啟動器驅動模式與用戶端渲染參數。",
                PerfectWorldLang.JaJp => "公式ランチャーの起動方式とクライアントのグラフィック API を設定します。",
                PerfectWorldLang.KoKr => "공식 런처 구동 방식 및 클라이언트 렌더링 옵션을 설정합니다.",
                _                     => "Customize how the official vendor launcher is driven and client rendering flags."
            },
            "Settings.LaunchModeTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "启动方式",
                PerfectWorldLang.ZhTw => "啟動方式",
                PerfectWorldLang.JaJp => "起動方式",
                PerfectWorldLang.KoKr => "실행 방식",
                _                     => "Launch Mode"
            },
            "Settings.LaunchModeDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "「自动点击」在管理员权限下模拟点击官方启动器按钮，可保留语音对账与完整检查；权限不足时自动回退至 /autoplay。",
                PerfectWorldLang.ZhTw => "「自動點擊」在系統管理員權限下模擬點擊官方啟動器按鈕，可保留語音對帳與完整檢查；權限不足時自動回退至 /autoplay。",
                PerfectWorldLang.JaJp => "「自動クリック」は管理者権限時に公式ランチャーの開始ボタンを押下し音声整合を保ちます。非管理者時は /autoplay へ自動フォールバックします。",
                PerfectWorldLang.KoKr => "「자동 클릭」은 관리자 권한으로 공식 런처 시작 버튼을 눌러 음성 정합성을 유지하며, 권한 부족 시 /autoplay로 자동 전환됩니다.",
                _                     => "'Auto-Click' clicks the official launcher's Play button when elevated to preserve resource/voice checks; falls back to /autoplay when not elevated."
            },
            "Settings.LaunchModeAutoClick" => lang switch
            {
                PerfectWorldLang.ZhCn => "自动点击「开始游戏」（推荐）",
                PerfectWorldLang.ZhTw => "自動點擊「開始遊戲」（推薦）",
                PerfectWorldLang.JaJp => "「ゲーム開始」自動クリック（推奨）",
                PerfectWorldLang.KoKr => "「게임 시작」 자동 클릭 (권장)",
                _                     => "Auto-Click Play Button (Recommended)"
            },
            "Settings.LaunchModeAutoplay" => lang switch
            {
                PerfectWorldLang.ZhCn => "使用 /autoplay 快速直启（跳过启动器内检查）",
                PerfectWorldLang.ZhTw => "使用 /autoplay 快速直啟（略過啟動器內檢查）",
                PerfectWorldLang.JaJp => "/autoplay で高速起動（ランチャー内チェックをスキップ）",
                PerfectWorldLang.KoKr => "/autoplay 빠른 실행 (런처 검사 건너뛰기)",
                _                     => "Fast /autoplay (Skip Launcher Check)"
            },
            "Settings.LaunchModeManual" => lang switch
            {
                PerfectWorldLang.ZhCn => "仅打开官方启动器（手动点击启动）",
                PerfectWorldLang.ZhTw => "僅開啟官方啟動器（手動點擊啟動）",
                PerfectWorldLang.JaJp => "公式ランチャーのみ表示（手動で開始）",
                PerfectWorldLang.KoKr => "공식 런처만 열기 (수동 시작)",
                _                     => "Open Official Launcher (Manual Click)"
            },
            "Settings.HideLauncherTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "无感隐身启动（隐藏官方启动器窗口）",
                PerfectWorldLang.ZhTw => "無感隱身啟動（隱藏官方啟動器視窗）",
                PerfectWorldLang.JaJp => "シームレス起動（公式ランチャーを非表示）",
                PerfectWorldLang.KoKr => "심리스 실행 (공식 런처 창 숨기기)",
                _                     => "Seamless Launch (Hide Official Launcher)"
            },
            "Settings.HideLauncherDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "自动点击模式下全程隐身运行官方启动器并关闭其背景视频与音效，不抢焦点、不留任务栏/托盘残影；遇到冲突、更新或报错弹窗时会自动显形。游戏内登录浮层不受影响。排障时可关闭此项。",
                PerfectWorldLang.ZhTw => "自動點擊模式下全程隱身執行官方啟動器並關閉背景影片與音效，不搶焦點、不留工作列/系統匣殘影；遇到衝突、更新或錯誤彈窗時會自動顯形。遊戲內登入浮層不受影響。排障時可關閉此項。",
                PerfectWorldLang.JaJp => "自動クリック時に公式ランチャーを完全非表示（動画・音声オフ）で起動し、フォーカス奪取やタスクバー表示を防ぎます。競合・更新・エラー発生時は自動表示され、ゲーム内ログイン画面には影響しません。",
                PerfectWorldLang.KoKr => "자동 클릭 모드에서 공식 런처를 완전히 숨긴 채(동영상·소리 비활성화) 실행하여 포커스 방해와 작업 표시줄 잔상을 없앱니다. 충돌·업데이트·오류 발생 시 자동으로 표시되며 게임 내 로그인 창에는 영향을 주지 않습니다.",
                _                     => "Run the official launcher invisibly in Auto-Click mode (with /mute /disableVideo, no taskbar/tray flash or focus steal). Automatically reveals itself if a conflict, update, or error dialog needs attention; in-game login overlays stay unaffected. Turn off for troubleshooting."
            },
            "Settings.GraphicsApiTitle" => lang switch
            {
                PerfectWorldLang.ZhCn => "图形 API",
                PerfectWorldLang.ZhTw => "圖形 API",
                PerfectWorldLang.JaJp => "グラフィックス API",
                PerfectWorldLang.KoKr => "그래픽 API",
                _                     => "Graphics API"
            },
            "Settings.GraphicsApiDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "选择客户端启动时附加的 DirectX 渲染参数；若填写了自定义启动参数则优先尊重自定义参数。",
                PerfectWorldLang.ZhTw => "選擇用戶端啟動時附加的 DirectX 渲染參數；若填寫了自訂啟動參數則優先尊重自訂參數。",
                PerfectWorldLang.JaJp => "クライアント起動時に付与する DirectX 引数を選択します（カスタム起動引数が指定されている場合はそちらを優先）。",
                PerfectWorldLang.KoKr => "클라이언트 실행 시 추가할 DirectX 렌더링 옵션을 선택합니다 (사용자 지정 인수가 있으면 우선 적용).",
                _                     => "Append a DirectX backend flag on launch (custom user start arguments take precedence when specified)."
            },
            "Settings.GraphicsApiDefault" => lang switch
            {
                PerfectWorldLang.ZhCn => "游戏默认",
                PerfectWorldLang.ZhTw => "遊戲預設",
                PerfectWorldLang.JaJp => "ゲーム既定",
                PerfectWorldLang.KoKr => "게임 기본값",
                _                     => "Game Default"
            },

            // ---- Voice Packs ----
            "Settings.VoiceSection" => lang switch
            {
                PerfectWorldLang.ZhCn => "语音包管理",
                PerfectWorldLang.ZhTw => "語音包管理",
                PerfectWorldLang.JaJp => "ボイスパック管理",
                PerfectWorldLang.KoKr => "음성 팩 관리",
                _                     => "Voice Pack Management"
            },
            "Settings.VoiceDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "控制安装/更新阶段是否主动拉取可选语音包。",
                PerfectWorldLang.ZhTw => "控制安裝/更新階段是否主動下載可選語音包。",
                PerfectWorldLang.JaJp => "インストールおよび更新時に追加ボイスパックを同期するかどうかを設定します。",
                PerfectWorldLang.KoKr => "설치 및 업데이트 시 선택적 음성 팩을 미리 동기화할지 설정합니다.",
                _                     => "Choose which optional voice packs are proactively synced during install and update."
            },
            "Settings.VoiceEntryTitleFmt" => lang switch
            {
                PerfectWorldLang.ZhCn => "预装 / 强制同步：{0}",
                PerfectWorldLang.ZhTw => "預裝 / 強制同步：{0}",
                PerfectWorldLang.JaJp => "事前導入 / 強制同期：{0}",
                PerfectWorldLang.KoKr => "사전 설치 / 강제 동기화: {0}",
                _                     => "Pre-install / Always Sync: {0}"
            },
            "Settings.VoiceEntryDescFmt" => lang switch
            {
                PerfectWorldLang.ZhCn => "开启后在安装和更新时强制下载并维护 {0} 语音包；关闭时全新安装不预装，但磁盘上已有的该语音包在更新时仍会自动保留并同步更新。",
                PerfectWorldLang.ZhTw => "開啟後在安裝與更新時強制下載並維護 {0} 語音包；關閉時全新安裝不預裝，但磁碟上已有的該語音包在更新時仍會自動保留並同步更新。",
                PerfectWorldLang.JaJp => "有効にすると {0} を常にダウンロード・更新します。無効でも既にインストール済みの場合は更新時に自動保持されます。",
                PerfectWorldLang.KoKr => "활성화하면 설치 및 업데이트 시 {0} 음성 팩을 항상 동기화합니다. 꺼져 있어도 이미 설치된 음성 팩은 업데이트 시 자동 유지됩니다.",
                _                     => "When enabled, {0} is always downloaded and kept up to date. When disabled, fresh installs skip it, while already-installed voice packs on disk are still preserved and delta-updated."
            },
            "Voice.pakchunk101" => lang switch
            {
                PerfectWorldLang.ZhCn => "中文语音 (CN)",
                PerfectWorldLang.ZhTw => "中文語音 (CN)",
                PerfectWorldLang.JaJp => "中国語ボイス (CN)",
                PerfectWorldLang.KoKr => "중국어 음성 (CN)",
                _                     => "Chinese Voice (CN)"
            },
            "Voice.pakchunk102" => lang switch
            {
                PerfectWorldLang.ZhCn => "日语语音 (JP)",
                PerfectWorldLang.ZhTw => "日語語音 (JP)",
                PerfectWorldLang.JaJp => "日本語ボイス (JP)",
                PerfectWorldLang.KoKr => "일본어 음성 (JP)",
                _                     => "Japanese Voice (JP)"
            },
            "Voice.pakchunk103" => lang switch
            {
                PerfectWorldLang.ZhCn => "英语语音 (EN)",
                PerfectWorldLang.ZhTw => "英語語音 (EN)",
                PerfectWorldLang.JaJp => "英語ボイス (EN)",
                PerfectWorldLang.KoKr => "영어 음성 (EN)",
                _                     => "English Voice (EN)"
            },
            "Voice.pakchunk104" => lang switch
            {
                PerfectWorldLang.ZhCn => "韩语语音 (KR)",
                PerfectWorldLang.ZhTw => "韓語語音 (KR)",
                PerfectWorldLang.JaJp => "韓国語ボイス (KR)",
                PerfectWorldLang.KoKr => "한국어 음성 (KR)",
                _                     => "Korean Voice (KR)"
            },

            // ---- Plugin & Region Metadata (NTE) ----
            "Nte.PluginName" => lang switch
            {
                PerfectWorldLang.ZhCn => "《异环》完美世界插件",
                PerfectWorldLang.ZhTw => "《異環》完美世界外掛",
                PerfectWorldLang.JaJp => "Neverness To Everness プラグイン",
                PerfectWorldLang.KoKr => "이환 (NTE) 플러그인",
                _                     => "Neverness To Everness Plugin"
            },
            "Nte.PluginDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "Collapse 启动器《异环》(Neverness To Everness) 多区服插件（支持国服/B站/国际服/台港澳服）。",
                PerfectWorldLang.ZhTw => "Collapse 啟動器《異環》(Neverness To Everness) 多區服外掛（支援陸服/B站/國際服/台港澳服）。",
                PerfectWorldLang.JaJp => "Collapse Launcher 用「Neverness To Everness」マルチリージョンプラグイン（CN / Bilibili / Global / TW）。",
                PerfectWorldLang.KoKr => "Collapse Launcher용 이환(Neverness To Everness) 멀티 리전 플러그인 (CN / Bilibili / Global / TW).",
                _                     => "Multi-region Neverness To Everness (NTE) plugin for Collapse Launcher (CN / Bilibili / Global / Taiwan)."
            },
            "Nte.ZoneFullName.CN" => lang switch
            {
                PerfectWorldLang.ZhCn => "异环（中国大陆官服）",
                PerfectWorldLang.ZhTw => "異環（中國大陸官服）",
                PerfectWorldLang.JaJp => "Neverness To Everness（中国大陸公式）",
                PerfectWorldLang.KoKr => "이환 (중국 본토 공식)",
                _                     => "Neverness To Everness (Mainland China)"
            },
            "Nte.ZoneFullName.Bilibili" => lang switch
            {
                PerfectWorldLang.ZhCn => "异环（中国大陆 Bilibili 服）",
                PerfectWorldLang.ZhTw => "異環（中國大陸 Bilibili 服）",
                PerfectWorldLang.JaJp => "Neverness To Everness（中国大陸 Bilibili）",
                PerfectWorldLang.KoKr => "이환 (중국 본토 Bilibili)",
                _                     => "Neverness To Everness (Mainland China - Bilibili)"
            },
            "Nte.ZoneFullName.Global" => lang switch
            {
                PerfectWorldLang.ZhCn => "异环（国际服）",
                PerfectWorldLang.ZhTw => "異環（國際服）",
                PerfectWorldLang.JaJp => "Neverness To Everness（グローバル版）",
                PerfectWorldLang.KoKr => "이환 (글로벌 서버)",
                _                     => "Neverness To Everness (Global)"
            },
            "Nte.ZoneFullName.Taiwan" => lang switch
            {
                PerfectWorldLang.ZhCn => "异环（台港澳服）",
                PerfectWorldLang.ZhTw => "異環（台港澳服）",
                PerfectWorldLang.JaJp => "Neverness To Everness（台湾・香港・マカオ版）",
                PerfectWorldLang.KoKr => "이환 (대만/홍콩/마카오)",
                _                     => "Neverness To Everness (Taiwan / HK / MO)"
            },
            "Nte.ZoneDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "《异环》(Neverness To Everness) 是一款由完美世界发行、Hotta Studio 开发的都市奇幻开放世界 RPG。",
                PerfectWorldLang.ZhTw => "《異環》(Neverness To Everness) 是一款由完美世界發行、Hotta Studio 開發的都市奇幻開放世界 RPG。",
                PerfectWorldLang.JaJp => "「Neverness To Everness」は Hotta Studio 開発・Perfect World 配信の超現実アーバンオープンワールド RPG です。",
                PerfectWorldLang.KoKr => "이환(Neverness To Everness)은 Hotta Studio가 개발하고 Perfect World가 배급하는 어반 판타지 오픈월드 RPG입니다.",
                _                     => "Neverness To Everness (NTE) is a supernatural urban open-world RPG developed by Hotta Studio and published by Perfect World."
            },

            // ---- Plugin & Region Metadata (P5X) ----
            "P5x.PluginName" => lang switch
            {
                PerfectWorldLang.ZhCn => "《女神异闻录：夜幕魅影》完美世界插件",
                PerfectWorldLang.ZhTw => "《女神異聞錄：夜幕魅影》完美世界外掛",
                PerfectWorldLang.JaJp => "Persona 5: The Phantom X プラグイン",
                PerfectWorldLang.KoKr => "페르소나 5: 더 팬텀 X 플러그인",
                _                     => "Persona 5: The Phantom X Plugin"
            },
            "P5x.PluginDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "Collapse 启动器《女神异闻录：夜幕魅影》(P5X) 多区服插件（支持国服/台港澳服/韩服/东南亚服）。",
                PerfectWorldLang.ZhTw => "Collapse 啟動器《女神異聞錄：夜幕魅影》(P5X) 多區服外掛（支援陸服/台港澳服/韓服/東南亞服）。",
                PerfectWorldLang.JaJp => "Collapse Launcher 用「ペルソナ5: The Phantom X (P5X)」マルチリージョンプラグイン（CN / TW / KR / SEA）。",
                PerfectWorldLang.KoKr => "Collapse Launcher용 페르소나 5: 더 팬텀 X (P5X) 멀티 리전 플러그인 (CN / TW / KR / SEA).",
                _                     => "Multi-region Persona 5: The Phantom X (P5X) plugin for Collapse Launcher (CN / TW / KR / SEA)."
            },
            "P5x.ZoneFullName.CN" => lang switch
            {
                PerfectWorldLang.ZhCn => "女神异闻录：夜幕魅影（中国大陆）",
                PerfectWorldLang.ZhTw => "女神異聞錄：夜幕魅影（中國大陸）",
                PerfectWorldLang.JaJp => "Persona 5: The Phantom X（中国大陸）",
                PerfectWorldLang.KoKr => "페르소나 5: 더 팬텀 X (중국 본토)",
                _                     => "Persona 5: The Phantom X (Mainland China)"
            },
            "P5x.ZoneFullName.Taiwan" => lang switch
            {
                PerfectWorldLang.ZhCn => "女神异闻录：夜幕魅影（台港澳服）",
                PerfectWorldLang.ZhTw => "女神異聞錄：夜幕魅影（台港澳服）",
                PerfectWorldLang.JaJp => "Persona 5: The Phantom X（台湾・香港・マカオ版）",
                PerfectWorldLang.KoKr => "페르소나 5: 더 팬텀 X (대만/홍콩/마카오)",
                _                     => "Persona 5: The Phantom X (Taiwan / HK / MO)"
            },
            "P5x.ZoneFullName.Korea" => lang switch
            {
                PerfectWorldLang.ZhCn => "女神异闻录：夜幕魅影（韩服）",
                PerfectWorldLang.ZhTw => "女神異聞錄：夜幕魅影（韓服）",
                PerfectWorldLang.JaJp => "Persona 5: The Phantom X（韓国版）",
                PerfectWorldLang.KoKr => "페르소나 5: 더 팬텀 X (한국 서버)",
                _                     => "Persona 5: The Phantom X (Korea)"
            },
            "P5x.ZoneFullName.SEA" => lang switch
            {
                PerfectWorldLang.ZhCn => "女神异闻录：夜幕魅影（东南亚服）",
                PerfectWorldLang.ZhTw => "女神異聞錄：夜幕魅影（東南亞服）",
                PerfectWorldLang.JaJp => "Persona 5: The Phantom X（東南アジア版）",
                PerfectWorldLang.KoKr => "페르소나 5: 더 팬텀 X (동남아시아)",
                _                     => "Persona 5: The Phantom X (Southeast Asia)"
            },
            "P5x.ZoneDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "《女神异闻录：夜幕魅影》(P5X) 是一款由 ATLUS 授权、完美世界发行的都市奇幻角色扮演游戏。",
                PerfectWorldLang.ZhTw => "《女神異聞錄：夜幕魅影》(P5X) 是一款由 ATLUS 授權、完美世界發行的都市奇幻角色扮演遊戲。",
                PerfectWorldLang.JaJp => "「ペルソナ5: The Phantom X (P5X)」は ATLUS 公認・Perfect World 配信の都市型ファンタジー RPG です。",
                PerfectWorldLang.KoKr => "페르소나 5: 더 팬텀 X (P5X)는 ATLUS 공식 라이선스, Perfect World 배급 어반 판타지 RPG입니다.",
                _                     => "Persona 5: The Phantom X (P5X) is an urban fantasy RPG licensed by ATLUS and published by Perfect World."
            },

            // ---- Plugin & Region Metadata (ToF / Tower of Fantasy) ----
            "Tof.PluginName" => lang switch
            {
                PerfectWorldLang.ZhCn => "《幻塔》完美世界插件",
                PerfectWorldLang.ZhTw => "《幻塔》完美世界外掛",
                PerfectWorldLang.JaJp => "Tower of Fantasy（幻塔）プラグイン",
                PerfectWorldLang.KoKr => "타워 오브 판타지 (환탑) 플러그인",
                _                     => "Tower of Fantasy Plugin"
            },
            "Tof.PluginDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "Collapse 启动器《幻塔》(Tower of Fantasy) 多区服插件（支持国服 / 国际服[含欧美·日·韩·东南亚] / 台港澳服）。",
                PerfectWorldLang.ZhTw => "Collapse 啟動器《幻塔》(Tower of Fantasy) 多區服外掛（支援陸服 / 國際服[含歐美·日·韓·東南亞] / 台港澳服）。",
                PerfectWorldLang.JaJp => "Collapse Launcher 用「Tower of Fantasy（幻塔）」マルチリージョンプラグイン（CN / Global［日・韓・欧米・SEA 統合］/ TW）。",
                PerfectWorldLang.KoKr => "Collapse Launcher용 타워 오브 판타지(환탑) 멀티 리전 플러그인 (CN / Global[한국·일본·글로벌 통합] / TW).",
                _                     => "Multi-region Tower of Fantasy (ToF) plugin for Collapse Launcher (CN / Global [EN·JP·KR·SEA] / Taiwan)."
            },
            "Tof.ZoneFullName.CN" => lang switch
            {
                PerfectWorldLang.ZhCn => "幻塔（中国大陆官服）",
                PerfectWorldLang.ZhTw => "幻塔（中國大陸官服）",
                PerfectWorldLang.JaJp => "Tower of Fantasy（中国大陸公式）",
                PerfectWorldLang.KoKr => "타워 오브 판타지 (중국 본토 공식)",
                _                     => "Tower of Fantasy (Mainland China)"
            },
            "Tof.ZoneFullName.Global" => lang switch
            {
                PerfectWorldLang.ZhCn => "幻塔（国际服 · 欧美/日/韩/东南亚）",
                PerfectWorldLang.ZhTw => "幻塔（國際服 · 歐美/日/韓/東南亞）",
                PerfectWorldLang.JaJp => "Tower of Fantasy（グローバル統合版 · 日/韓/欧米/SEA）",
                PerfectWorldLang.KoKr => "타워 오브 판타지 (글로벌 통합 서버 · 한국/일본/글로벌)",
                _                     => "Tower of Fantasy (Global - EN / JP / KR / SEA)"
            },
            "Tof.ZoneFullName.Taiwan" => lang switch
            {
                PerfectWorldLang.ZhCn => "幻塔（台港澳服）",
                PerfectWorldLang.ZhTw => "幻塔（台港澳服）",
                PerfectWorldLang.JaJp => "Tower of Fantasy（台湾・香港・マカオ版）",
                PerfectWorldLang.KoKr => "타워 오브 판타지 (대만/홍콩/마카오)",
                _                     => "Tower of Fantasy (Taiwan / HK / MO)"
            },
            "Tof.ZoneDesc" => lang switch
            {
                PerfectWorldLang.ZhCn => "《幻塔》(Tower of Fantasy) 是一款由完美世界发行、Hotta Studio 开发的轻科幻开放世界动作 RPG。",
                PerfectWorldLang.ZhTw => "《幻塔》(Tower of Fantasy) 是一款由完美世界發行、Hotta Studio 開發的輕科幻開放世界動作 RPG。",
                PerfectWorldLang.JaJp => "「Tower of Fantasy（幻塔）」は Hotta Studio 開発・Perfect World 配信の SF オープンワールド RPG です。",
                PerfectWorldLang.KoKr => "타워 오브 판타지(환탑)는 Hotta Studio가 개발하고 Perfect World가 배급하는 SF 오픈월드 액션 RPG입니다.",
                _                     => "Tower of Fantasy (ToF) is a sci-fi open-world action RPG developed by Hotta Studio and published by Perfect World."
            },

            // ---- Operational Error Messages ----
            "Error.InsufficientDiskSpaceFmt" => lang switch
            {
                PerfectWorldLang.ZhCn => "驱动器 '{0}' 剩余空间不足：需要 {1:F2} GiB（含 {2:F0} MiB 预留空间），当前可用 {3:F2} GiB。",
                PerfectWorldLang.ZhTw => "磁碟機 '{0}' 可用空間不足：需要 {1:F2} GiB（含 {2:F0} MiB 預留空間），目前可用 {3:F2} GiB。",
                PerfectWorldLang.JaJp => "ドライブ '{0}' の空き容量が不足しています（必要: {1:F2} GiB［予備 {2:F0} MiB 含む］、利用可能: {3:F2} GiB）。",
                PerfectWorldLang.KoKr => "드라이브 '{0}'의 여유 공간이 부족합니다 (필요: {1:F2} GiB [여유분 {2:F0} MiB 포함], 사용 가능: {3:F2} GiB).",
                _                     => "Insufficient disk space on drive '{0}'. Required {1:F2} GiB (including {2:F0} MiB reserve), available {3:F2} GiB."
            },
            "Error.DirectoryBusyFmt" => lang switch
            {
                PerfectWorldLang.ZhCn => "目录 '{0}' 正在执行另一项安装、更新、预下载或修复任务，请等待其完成后重试。",
                PerfectWorldLang.ZhTw => "目錄 '{0}' 正在執行另一項安裝、更新、預載或修復作業，請等待完成後重試。",
                PerfectWorldLang.JaJp => "'{0}' では別のインストール・更新・事前ダウンロードまたは修復が進行中です。",
                PerfectWorldLang.KoKr => "'{0}'에서 다른 설치, 업데이트, 사전 다운로드 또는 복구 작업이 진행 중입니다.",
                _                     => "Another install, update, preload, or repair operation is already active for '{0}'."
            },
            "Error.GameRunningFmt" => lang switch
            {
                PerfectWorldLang.ZhCn => "游戏进程 ({0}) 正在 '{1}' 中运行，请先关闭游戏后再执行安装、更新或修复。",
                PerfectWorldLang.ZhTw => "遊戲進程 ({0}) 正在 '{1}' 中執行，請先關閉遊戲後再進行安裝、更新或修復。",
                PerfectWorldLang.JaJp => "ゲームプロセス ({0}) が '{1}' で実行中です。終了してからインストール・更新・修復を行ってください。",
                PerfectWorldLang.KoKr => "게임 프로세스({0})가 '{1}'에서 실행 중입니다. 게임을 종료한 후 설치, 업데이트 또는 복구를 진행하세요.",
                _                     => "The game process ({0}) is currently running from '{1}'. Close the game before installing, updating, or repairing."
            },
            "Error.LauncherRunningFmt" => lang switch
            {
                PerfectWorldLang.ZhCn => "官方启动器进程 ({0}.exe) 正在 '{1}' 中运行，请先关闭后再执行安装、更新或修复。",
                PerfectWorldLang.ZhTw => "官方啟動器進程 ({0}.exe) 正在 '{1}' 中執行，請先關閉後再進行安裝、更新或修復。",
                PerfectWorldLang.JaJp => "公式ランチャー ({0}.exe) が '{1}' で実行中です。終了してから操作してください。",
                PerfectWorldLang.KoKr => "공식 런처 프로세스({0}.exe)가 '{1}'에서 실행 중입니다. 종료한 후 진행하세요.",
                _                     => "The official launcher process ({0}.exe) is currently running from '{1}'. Close it before installing, updating, or repairing."
            },

            _ => key
        };
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), args);

    public static string GetVoiceDisplayName(string tag, string fallbackDisplayName, string? locale = null)
    {
        string key = "Voice." + tag.ToLowerInvariant();
        string localized = Get(key, locale);
        return localized == key ? fallbackDisplayName : localized;
    }
}
