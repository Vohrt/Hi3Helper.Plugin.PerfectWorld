using System;

namespace Hi3Helper.PerfectWorld.Core.Management.Api;

/// <summary>
///     HTML layout dialect of a Perfect World launcher news page. Different pw_sdk titles ship different
///     markup for the same conceptual content, so the parser needs to know which structure to expect.
/// </summary>
public enum PerfectWorldNewsLayout
{
    /// <summary>
    ///     异环 / NTE (<c>yh.wanmei.com/launcher/launcher_ob.html</c> and NTE Global localized pages): three
    ///     <c>&lt;div class="news-cont"&gt;</c> blocks plus a <c>&lt;ul class="ewm-list"&gt;</c> social sidebar.
    /// </summary>
    NewsContEwmList,

    /// <summary>
    ///     P5X (<c>p5x.wanmei.com/launcher/launcher_platform.html</c>): a single
    ///     <c>&lt;div class="bd news"&gt;</c> holding three <c>&lt;ul&gt;</c> blocks plus a
    ///     <c>&lt;div class="share-box"&gt;</c> social list of <c>share-icon-*</c> entries.
    /// </summary>
    BdNewsShareBox,

    /// <summary>
    ///     Iwplay Taiwan (<c>nte.iwplay.com.tw</c> / <c>www.p5x.com.tw</c> / <c>www.hotta.com.tw</c>): separate CMS
    ///     carousel HTML fragment (<c>CmsBanner/ubanner_A.html</c>) and three per-category news fragments
    ///     (<c>news/indexS_1..3.html</c>).
    /// </summary>
    IwplayTaiwan,

    /// <summary>
    ///     Tower of Fantasy Global (<c>tof.perfectworld.com</c>): localized JS feeds for PC announcements
    ///     (<c>include/indexGamenewsJson.js</c>), carousel banners (<c>include/indexNewspicJson.js</c>), and regional
    ///     social media links (<c>js/publicDown.js</c>).
    /// </summary>
    TofGlobalJs
}

/// <summary>
///     Per-game configuration for the news / carousel / social-media provider. These endpoints live on
///     the publisher's marketing website (not the pw_sdk resource CDN) and are game-specific, so a thin
///     plugin supplies them and the core stays reusable across Perfect World titles.
/// </summary>
public sealed class PerfectWorldNewsConfig
{
    /// <summary>
    ///     The launcher news web page that embeds the news list and social-media (QR) sidebar, e.g.
    ///     <c>https://yh.wanmei.com/launcher/launcher_ob.html?expand=1</c>.
    /// </summary>
    public required string NewsPageUrl { get; init; }

    /// <summary>
    ///     Optional locale-aware resolver returning the news page URL for the active host locale
    ///     (e.g. NTE Global <c>launcher_ob2_{suffix}.html</c>). Takes precedence over <see cref="NewsPageUrl"/>.
    /// </summary>
    public Func<string?, string>? NewsPageUrlResolver { get; init; }

    /// <summary>
    ///     Origin used to absolutize the relative news links found on <see cref="NewsPageUrl"/>, e.g.
    ///     <c>https://yh.wanmei.com</c>.
    /// </summary>
    public required string NewsLinkBaseUrl { get; init; }

    /// <summary>
    ///     Optional JS document exposing the carousel/banner data as <c>var yh_data_data = { "lb1": [...] }</c>.
    ///     When null the carousel is left empty (unless <see cref="TaiwanCarouselHtmlUrl"/> is configured).
    /// </summary>
    public string? BannerJsUrl { get; init; }

    /// <summary>
    ///     Name of the JSON array property inside <see cref="BannerJsUrl"/> that holds the launcher carousel entries,
    ///     e.g. <c>lb1</c> for 异环, <c>lb1_en</c> for NTE Global, or <c>PC_Launcher</c> for P5X.
    /// </summary>
    public string BannerJsCarouselKey { get; init; } = "lb1";

    /// <summary>
    ///     When <see langword="true"/>, inspects the fetched news HTML for a localized
    ///     <c>setNewsBanner('lb1_xxx')</c> call and prefers that key when parsing <see cref="BannerJsUrl"/>.
    /// </summary>
    public bool DetectBannerCarouselKeyFromHtml { get; init; }

    /// <summary>
    ///     Optional Iwplay Taiwan CMS banner HTML fragment URL (used when <see cref="Layout"/> is
    ///     <see cref="PerfectWorldNewsLayout.IwplayTaiwan"/>).
    /// </summary>
    public string? TaiwanCarouselHtmlUrl { get; init; }

    /// <summary>
    ///     Optional ordered Iwplay Taiwan news HTML fragment URLs mapped to Info, Notice, and Event categories.
    /// </summary>
    public string[]? TaiwanNewsFragmentUrls { get; init; }

    /// <summary>
    ///     Optional JS document exposing per-locale social media &amp; official links (e.g. ToF Global
    ///     <c>https://tof.perfectworld.com/js/publicDown.js</c>).
    /// </summary>
    public string? SocialJsUrl { get; init; }

    /// <summary>Optional <c>Referer</c> header sent with every request (some CDNs require it).</summary>
    public string? Referer { get; init; }

    /// <summary>
    ///     HTML structure of <see cref="NewsPageUrl"/>. Defaults to <see cref="PerfectWorldNewsLayout.NewsContEwmList"/>
    ///     (异环 / NTE); P5X sets <see cref="PerfectWorldNewsLayout.BdNewsShareBox"/>; NTE Taiwan sets
    ///     <see cref="PerfectWorldNewsLayout.IwplayTaiwan"/>.
    /// </summary>
    public PerfectWorldNewsLayout Layout { get; init; } = PerfectWorldNewsLayout.NewsContEwmList;
}
