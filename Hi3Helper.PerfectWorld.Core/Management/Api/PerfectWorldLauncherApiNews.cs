using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices.Marshalling;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.Plugin.Core.Management.Api;
using Hi3Helper.Plugin.Core.Utility;
using Hi3Helper.PerfectWorld.Core.Localization;
using Hi3Helper.PerfectWorld.Core.Utils;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.PerfectWorld.Core.Management.Api;

/// <summary>
///     News / carousel / social-media provider for Perfect World launcher pages.
///     <para>
///         pw_sdk titles have no JSON launcher-content API; instead the official web launcher page embeds
///         everything as HTML plus a small companion JS document for the banner carousel. The HTML markup
///         differs per title, so <see cref="PerfectWorldNewsConfig.Layout"/> selects the dialect:
///         <list type="bullet">
///             <item>
///                 <see cref="PerfectWorldNewsLayout.NewsContEwmList"/> (异环 / NTE): three
///                 <c>&lt;div class="news-cont"&gt;</c> news blocks + a <c>&lt;ul class="ewm-list"&gt;</c>
///                 social sidebar of <c>icon-*</c> entries.
///             </item>
///             <item>
///                 <see cref="PerfectWorldNewsLayout.BdNewsShareBox"/> (P5X): one
///                 <c>&lt;div class="bd news"&gt;</c> holding three <c>&lt;ul&gt;</c> news blocks + a
///                 <c>&lt;div class="share-box"&gt;</c> of <c>share-icon-*</c> social entries.
///             </item>
///             <item>Carousel: <c>var *_data_data = { "&lt;key&gt;": [...] }</c> exposing each banner's image + link.</item>
///         </list>
///         All parsing is done with source-generated regex + <see cref="JsonDocument"/> to stay
///         NativeAOT-safe with no third-party HTML/JSON dependencies.
///     </para>
/// </summary>
[GeneratedComClass]
public partial class PerfectWorldLauncherApiNews : LauncherApiNewsBase
{
    private readonly PerfectWorldNewsConfig _config;

    private List<NewsItem>     _newsItems     = [];
    private List<CarouselItem> _carouselItems = [];
    private List<SocialItem>   _socialItems   = [];

    public PerfectWorldLauncherApiNews(PerfectWorldNewsConfig config)
    {
        _config = config;
    }

    [field: AllowNull]
    [field: MaybeNull]
    protected override HttpClient ApiResponseHttpClient
    {
        get
        {
            if (field is not null)
            {
                return field;
            }

            PluginHttpClientBuilder builder = new PluginHttpClientBuilder()
                .SetAllowedDecompression(DecompressionMethods.All)
                .AllowRedirections()
                .AllowUntrustedCert()
                .AllowCookies()
                .SetUserAgent("Mozilla/5.0 (Windows NT 10.0; Win64; x64) CollapsePlugin/1.0");

            if (!string.IsNullOrEmpty(_config.Referer))
            {
                builder.AddHeader("Referer", _config.Referer);
            }

            return field = builder.Create();
        }
        set;
    }

    protected override async Task<int> InitAsync(CancellationToken token)
    {
        string newsPageUrl = _config.NewsPageUrlResolver?.Invoke(SharedStatic.PluginLocaleCode)
                             ?? _config.NewsPageUrl;
        string? detectedCarouselKey = null;

        if (_config.Layout == PerfectWorldNewsLayout.IwplayTaiwan)
        {
            await InitTaiwanAsync(newsPageUrl, token).ConfigureAwait(false);
            SharedStatic.InstanceLogger.LogInformation(
                "[PerfectWorldNews] Parsed (IwplayTaiwan) News={News}, Carousel={Carousel}, Social={Social}",
                _newsItems.Count, _carouselItems.Count, _socialItems.Count);
            return 0;
        }

        if (_config.Layout == PerfectWorldNewsLayout.TofGlobalJs)
        {
            await InitTofGlobalJsAsync(newsPageUrl, token).ConfigureAwait(false);
            SharedStatic.InstanceLogger.LogInformation(
                "[PerfectWorldNews] Parsed (TofGlobalJs) News={News}, Carousel={Carousel}, Social={Social}",
                _newsItems.Count, _carouselItems.Count, _socialItems.Count);
            return 0;
        }

        // News + social media come from a single HTML page.
        string? fetchedHtml = null;
        try
        {
            fetchedHtml  = await ApiResponseHttpClient.GetStringAsync(newsPageUrl, token).ConfigureAwait(false);
            _newsItems   = ParseNews(fetchedHtml);
            _socialItems = ParseSocial(fetchedHtml, newsPageUrl);

            if (_config.DetectBannerCarouselKeyFromHtml)
            {
                Match keyMatch = SetNewsBannerKeyRegex().Match(fetchedHtml);
                if (keyMatch.Success)
                {
                    detectedCarouselKey = keyMatch.Groups[1].Value;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger.LogWarning("[PerfectWorldNews] Failed to fetch/parse news page '{Url}': {Msg}",
                newsPageUrl, ex.Message);
        }

        // Carousel banners come from a companion JS document.
        if (!string.IsNullOrEmpty(_config.BannerJsUrl))
        {
            try
            {
                string js = await ApiResponseHttpClient.GetStringAsync(_config.BannerJsUrl, token).ConfigureAwait(false);
                List<CarouselItem> parsed = !string.IsNullOrEmpty(detectedCarouselKey)
                    ? ParseCarousel(js, detectedCarouselKey)
                    : [];
                if (parsed.Count == 0 && !string.Equals(detectedCarouselKey, _config.BannerJsCarouselKey, StringComparison.Ordinal))
                {
                    parsed = ParseCarousel(js, _config.BannerJsCarouselKey);
                }

                _carouselItems = parsed;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                SharedStatic.InstanceLogger.LogWarning("[PerfectWorldNews] Failed to fetch/parse banner JS: {Msg}", ex.Message);
            }
        }

        // Fallback: some regional pages (e.g. P5X Korea) embed slides directly as <div class="swiper-slide"> items.
        if (_carouselItems.Count == 0 && !string.IsNullOrEmpty(fetchedHtml))
        {
            _carouselItems = ParseInlineSwiperCarousel(fetchedHtml, newsPageUrl);
        }

        SharedStatic.InstanceLogger.LogInformation(
            "[PerfectWorldNews] Parsed News={News}, Carousel={Carousel}, Social={Social}",
            _newsItems.Count, _carouselItems.Count, _socialItems.Count);
        return 0;
    }

    private async Task InitTaiwanAsync(string launcherPageUrl, CancellationToken token)
    {
        if (!string.IsNullOrEmpty(_config.TaiwanCarouselHtmlUrl))
        {
            try
            {
                string bannerHtml = await ApiResponseHttpClient.GetStringAsync(_config.TaiwanCarouselHtmlUrl, token)
                    .ConfigureAwait(false);
                _carouselItems = ParseTaiwanCarousel(bannerHtml, DateTimeOffset.UtcNow);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                SharedStatic.InstanceLogger.LogWarning("[PerfectWorldNews] Failed to fetch/parse Taiwan banner HTML: {Msg}",
                    ex.Message);
            }
        }

        if (_config.TaiwanNewsFragmentUrls is { Length: > 0 } fragmentUrls)
        {
            var allNews = new List<NewsItem>();
            LauncherNewsEntryType[] types =
                [LauncherNewsEntryType.Info, LauncherNewsEntryType.Notice, LauncherNewsEntryType.Event];

            for (int i = 0; i < fragmentUrls.Length; i++)
            {
                string url = fragmentUrls[i];
                if (string.IsNullOrWhiteSpace(url)) continue;

                LauncherNewsEntryType type = i < types.Length ? types[i] : LauncherNewsEntryType.Event;
                try
                {
                    string fragmentHtml = await ApiResponseHttpClient.GetStringAsync(url, token).ConfigureAwait(false);
                    allNews.AddRange(ParseTaiwanNews(fragmentHtml, type));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    SharedStatic.InstanceLogger.LogWarning(
                        "[PerfectWorldNews] Failed to fetch/parse Taiwan news fragment '{Url}': {Msg}", url, ex.Message);
                }
            }

            _newsItems = allNews;
        }

        if (!string.IsNullOrEmpty(launcherPageUrl))
        {
            try
            {
                string pageHtml = await ApiResponseHttpClient.GetStringAsync(launcherPageUrl, token).ConfigureAwait(false);
                _socialItems = ParseSocialEwmList(pageHtml, launcherPageUrl);
                if (_socialItems.Count == 0)
                {
                    _socialItems = ParseSocialShareBoxTw(pageHtml, launcherPageUrl);
                }
                if (_socialItems.Count == 0)
                {
                    _socialItems = ParseSocialShareBox(pageHtml, launcherPageUrl);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                SharedStatic.InstanceLogger.LogWarning(
                    "[PerfectWorldNews] Failed to fetch/parse Taiwan launcher page: {Msg}", ex.Message);
            }
        }
    }

    public override void GetNewsEntries(out nint handle, out int count, out bool isDisposable, out bool isAllocated)
    {
        if (_newsItems.Count == 0)
        {
            InitializeEmpty(out handle, out count, out isDisposable, out isAllocated);
            return;
        }

        count = _newsItems.Count;
        PluginDisposableMemory<LauncherNewsEntry> memory = PluginDisposableMemory<LauncherNewsEntry>.Alloc(count);
        for (int i = 0; i < count; i++)
        {
            NewsItem item = _newsItems[i];
            memory[i].Write(item.Title, null, item.Url, item.Date, item.Type);
        }

        handle       = memory.AsSafePointer();
        isDisposable = true;
        isAllocated  = true;
    }

    public override void GetCarouselEntries(out nint handle, out int count, out bool isDisposable, out bool isAllocated)
    {
        if (_carouselItems.Count == 0)
        {
            InitializeEmpty(out handle, out count, out isDisposable, out isAllocated);
            return;
        }

        count = _carouselItems.Count;
        PluginDisposableMemory<LauncherCarouselEntry> memory = PluginDisposableMemory<LauncherCarouselEntry>.Alloc(count);
        for (int i = 0; i < count; i++)
        {
            CarouselItem item = _carouselItems[i];
            memory[i].Write(item.Title, item.Image, item.Link);
        }

        handle       = memory.AsSafePointer();
        isDisposable = true;
        isAllocated  = true;
    }

    public override void GetSocialMediaEntries(out nint handle, out int count, out bool isDisposable,
        out bool isAllocated)
    {
        if (_socialItems.Count == 0)
        {
            InitializeEmpty(out handle, out count, out isDisposable, out isAllocated);
            return;
        }

        count = _socialItems.Count;
        PluginDisposableMemory<LauncherSocialMediaEntry> memory =
            PluginDisposableMemory<LauncherSocialMediaEntry>.Alloc(count);
        for (int i = 0; i < count; i++)
        {
            SocialItem item        = _socialItems[i];
            string     displayName = PerfectWorldSocialMediaIcons.ResolveDisplayName(item.Key, item.Tip);

            ref LauncherSocialMediaEntry entry = ref memory[i];
            entry.WriteIcon(PerfectWorldSocialMediaIcons.Resolve(item.Key));
            entry.WriteIconHover(PerfectWorldSocialMediaIcons.Resolve(item.Key));
            entry.WriteDescription(displayName);

            if (!string.IsNullOrWhiteSpace(item.ClickUrl))
            {
                entry.WriteClickUrl(item.ClickUrl);
            }

            if (!string.IsNullOrWhiteSpace(item.QrImage))
            {
                entry.WriteQrImage(item.QrImage);
                entry.WriteQrImageDescription(string.IsNullOrWhiteSpace(item.Tip) ? displayName : item.Tip);
            }
        }

        handle       = memory.AsSafePointer();
        isDisposable = true;
        isAllocated  = true;
    }

    private List<NewsItem> ParseNews(string html)
    {
        return _config.Layout == PerfectWorldNewsLayout.BdNewsShareBox
            ? ParseNewsBdNews(html)
            : ParseNewsNewsCont(html);
    }

    // 异环 / NTE & 幻塔 / ToF CN: three separate <div class="news-cont"> or <div class="news_cont"> blocks.
    private List<NewsItem> ParseNewsNewsCont(string html)
    {
        var items = new List<NewsItem>();
        var urlIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        List<LauncherNewsEntryType> tabTypes = ParseHeaderTabTypes(NewsTabListRegex().Match(html));

        MatchCollection blocks = NewsContRegex().Matches(html);
        for (int b = 0; b < blocks.Count; b++)
        {
            LauncherNewsEntryType type = b < tabTypes.Count
                ? tabTypes[b]
                : b switch
                {
                    0 => LauncherNewsEntryType.Info,
                    1 => LauncherNewsEntryType.Notice,
                    _ => LauncherNewsEntryType.Event
                };

            foreach (Match li in GenericLiRegex().Matches(blocks[b].Groups[1].Value))
            {
                string body = li.Groups[1].Value;
                Match linkMatch = GenericAnchorRegex().Match(body);
                if (!linkMatch.Success) continue;

                string title = CleanHtmlText(linkMatch.Groups[2].Value);
                if (string.IsNullOrEmpty(title)) continue;

                string href = WebUtility.HtmlDecode(linkMatch.Groups[1].Value).Trim();
                string fullUrl = AbsolutizeUrl(href);

                MatchCollection spans = GenericSpanRegex().Matches(body);
                string date = spans.Count > 0 ? CleanHtmlText(spans[^1].Groups[1].Value) : string.Empty;
                if (string.IsNullOrEmpty(date))
                {
                    int afterAnchor = linkMatch.Index + linkMatch.Length;
                    if (afterAnchor < body.Length)
                    {
                        Match trailingDate = TrailingDateRegex().Match(body[afterAnchor..]);
                        if (trailingDate.Success)
                            date = trailingDate.Groups[1].Value.Trim();
                    }
                }

                // Some pages (e.g. ToF CN) have an "All/最新" tab first followed by "新闻" and "公告".
                // Deduplicate by URL while upgrading generic Info to a more specific Notice/Event badge.
                if (urlIndex.TryGetValue(fullUrl, out int existingIdx))
                {
                    if (items[existingIdx].Type == LauncherNewsEntryType.Info && type != LauncherNewsEntryType.Info)
                        items[existingIdx] = items[existingIdx] with { Type = type };
                    continue;
                }

                urlIndex[fullUrl] = items.Count;
                items.Add(new NewsItem(title, fullUrl, date, type));
            }
        }

        return items;
    }

    // P5X: one <div class="bd news"> holding three <ul> blocks. Category order follows <div class="hd"><ul><li>
    // labels when present (CN: 新闻/公告/活动 -> Info/Notice/Event; KR: 公告/新闻/活动 -> Notice/Info/Event).
    // Each item is <li><a href="URL " title="FULL TITLE"><span class="date">MM/DD</span><p>truncated</p></a></li>,
    // so the full title lives in the title attribute and the href carries a trailing space to trim.
    private List<NewsItem> ParseNewsBdNews(string html)
    {
        var items = new List<NewsItem>();

        Match block = BdNewsRegex().Match(html);
        if (!block.Success)
        {
            return items;
        }

        List<LauncherNewsEntryType> headerTypes = ParseBdNewsHeaderTypes(html);

        MatchCollection uls = BdNewsUlRegex().Matches(block.Groups[1].Value);
        for (int b = 0; b < uls.Count; b++)
        {
            LauncherNewsEntryType type = b < headerTypes.Count
                ? headerTypes[b]
                : b switch
                {
                    0 => LauncherNewsEntryType.Info,
                    1 => LauncherNewsEntryType.Notice,
                    _ => LauncherNewsEntryType.Event
                };

            foreach (Match im in BdNewsItemRegex().Matches(uls[b].Groups[1].Value))
            {
                string title = WebUtility.HtmlDecode(im.Groups[2].Value).Trim();
                if (string.IsNullOrEmpty(title))
                {
                    continue;
                }

                string href = WebUtility.HtmlDecode(im.Groups[1].Value).Trim();
                string date = WebUtility.HtmlDecode(im.Groups[3].Value).Trim();
                items.Add(new NewsItem(title, AbsolutizeUrl(href), date, type));
            }
        }

        return items;
    }

    private static List<LauncherNewsEntryType> ParseBdNewsHeaderTypes(string html) =>
        ParseHeaderTabTypes(BdNewsHdRegex().Match(html));

    private static List<LauncherNewsEntryType> ParseHeaderTabTypes(Match hdMatch)
    {
        var types = new List<LauncherNewsEntryType>(3);
        if (!hdMatch.Success)
        {
            return types;
        }

        MatchCollection lis = GenericLiRegex().Matches(hdMatch.Groups[1].Value);
        for (int i = 0; i < lis.Count; i++)
        {
            string label = CleanHtmlText(lis[i].Groups[1].Value);
            LauncherNewsEntryType mapped;
            if (label.Contains("公告", StringComparison.Ordinal) ||
                label.Contains("공지", StringComparison.Ordinal) ||
                label.Contains("notice", StringComparison.OrdinalIgnoreCase))
            {
                mapped = LauncherNewsEntryType.Notice;
            }
            else if (label.Contains("新闻", StringComparison.Ordinal) ||
                     label.Contains("新聞", StringComparison.Ordinal) ||
                     label.Contains("새소식", StringComparison.Ordinal) ||
                     label.Contains("news", StringComparison.OrdinalIgnoreCase))
            {
                mapped = LauncherNewsEntryType.Info;
            }
            else if (label.Contains("活动", StringComparison.Ordinal) ||
                     label.Contains("活動", StringComparison.Ordinal) ||
                     label.Contains("이벤트", StringComparison.Ordinal) ||
                     label.Contains("event", StringComparison.OrdinalIgnoreCase))
            {
                mapped = LauncherNewsEntryType.Event;
            }
            else
            {
                mapped = i switch
                {
                    0 => LauncherNewsEntryType.Info,
                    1 => LauncherNewsEntryType.Notice,
                    _ => LauncherNewsEntryType.Event
                };
            }

            types.Add(mapped);
        }

        return types;
    }

    private List<SocialItem> ParseSocial(string html, string? pageUrl = null)
    {
        if (_config.Layout == PerfectWorldNewsLayout.BdNewsShareBox)
            return ParseSocialShareBox(html, pageUrl);

        List<SocialItem> items = ParseSocialEwmList(html, pageUrl);
        if (items.Count == 0)
            items = ParseSocialNavBar(html, pageUrl);
        return items;
    }

    private List<SocialItem> ParseSocialNavBar(string html, string? pageUrl)
    {
        var items = new List<SocialItem>();
        Match nav = NavBarRegex().Match(html);
        if (!nav.Success) return items;

        foreach (Match anchor in GenericAnchorRegex().Matches(nav.Groups[1].Value))
        {
            string label = CleanHtmlText(anchor.Groups[2].Value);
            string? click = NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(anchor.Groups[1].Value).Trim(), pageUrl);
            if (string.IsNullOrEmpty(click)) continue;

            if (label.Contains("官网", StringComparison.Ordinal) ||
                label.Contains("官方网", StringComparison.Ordinal) ||
                items.Count == 0)
            {
                items.Add(new SocialItem("home", click, null, label));
                break;
            }
        }

        return items;
    }

    private async Task InitTofGlobalJsAsync(string newsJsUrl, CancellationToken token)
    {
        string? locale = SharedStatic.PluginLocaleCode;

        if (!string.IsNullOrEmpty(newsJsUrl))
        {
            try
            {
                string newsJs = await ApiResponseHttpClient.GetStringAsync(newsJsUrl, token).ConfigureAwait(false);
                string preferredPrefix = PerfectWorldLocalization.ResolveGlobalTofNewsPrefix(locale);
                _newsItems = ParseTofGlobalNewsJs(newsJs, preferredPrefix);
                if (_newsItems.Count == 0 && preferredPrefix != "enus")
                    _newsItems = ParseTofGlobalNewsJs(newsJs, "enus");
                if (_newsItems.Count == 0)
                    _newsItems = ParseTofGlobalNewsJs(newsJs, "eneu");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SharedStatic.InstanceLogger.LogWarning("[PerfectWorldNews] Failed to fetch/parse ToF Global news JS: {Msg}",
                    ex.Message);
            }
        }

        if (!string.IsNullOrEmpty(_config.BannerJsUrl))
        {
            try
            {
                string bannerJs = await ApiResponseHttpClient.GetStringAsync(_config.BannerJsUrl, token).ConfigureAwait(false);
                string preferredBanner = PerfectWorldLocalization.ResolveGlobalTofBannerPrefix(locale);
                _carouselItems = ParseTofGlobalBannerJs(bannerJs, preferredBanner);
                if (_carouselItems.Count == 0 && preferredBanner != "eneu")
                    _carouselItems = ParseTofGlobalBannerJs(bannerJs, "eneu");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SharedStatic.InstanceLogger.LogWarning("[PerfectWorldNews] Failed to fetch/parse ToF Global banner JS: {Msg}",
                    ex.Message);
            }
        }

        if (!string.IsNullOrEmpty(_config.SocialJsUrl))
        {
            try
            {
                string socialJs = await ApiResponseHttpClient.GetStringAsync(_config.SocialJsUrl, token).ConfigureAwait(false);
                string preferredLang = PerfectWorldLocalization.ResolveGlobalTofLinkDataLang(locale);
                _socialItems = ParseTofGlobalSocialJs(socialJs, preferredLang);
                if (_socialItems.Count == 0 && preferredLang != "en")
                    _socialItems = ParseTofGlobalSocialJs(socialJs, "en");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                SharedStatic.InstanceLogger.LogWarning("[PerfectWorldNews] Failed to fetch/parse ToF Global social JS: {Msg}",
                    ex.Message);
            }
        }
    }

    private List<NewsItem> ParseTofGlobalNewsJs(string script, string prefix)
    {
        var items = new List<NewsItem>();
        string? arraySlice = ExtractJsAssignedArray(script, prefix + "news_dataJson_pc");
        if (string.IsNullOrEmpty(arraySlice)) return items;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match entry in JsSimpleObjectRegex().Matches(arraySlice))
        {
            string obj = entry.Groups[1].Value;
            string? title = TryExtractJsDoubleQuotedField(obj, "title");
            string? rawUrl = TryExtractJsDoubleQuotedField(obj, "url");
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(rawUrl))
                continue;

            string fullUrl = AbsolutizeUrl(rawUrl.Trim());
            if (!seen.Add(fullUrl)) continue;

            string date = TryExtractJsDoubleQuotedField(obj, "time")?.Trim() ?? string.Empty;
            Match ymd = UrlYyyyMmDdRegex().Match(rawUrl);
            if (ymd.Success)
                date = $"{ymd.Groups[1].Value}/{ymd.Groups[2].Value}/{ymd.Groups[3].Value}";

            LauncherNewsEntryType type = rawUrl.Contains("/notice/", StringComparison.OrdinalIgnoreCase)
                ? LauncherNewsEntryType.Notice
                : rawUrl.Contains("/event/", StringComparison.OrdinalIgnoreCase)
                    ? LauncherNewsEntryType.Event
                    : LauncherNewsEntryType.Info;

            items.Add(new NewsItem(WebUtility.HtmlDecode(title).Trim(), fullUrl, date, type));
        }

        return items;
    }

    private static List<CarouselItem> ParseTofGlobalBannerJs(string script, string prefix)
    {
        var items = new List<CarouselItem>();
        string? arraySlice = ExtractJsAssignedArray(script, prefix + "news_data");
        if (string.IsNullOrEmpty(arraySlice)) return items;

        try
        {
            using var doc = JsonDocument.Parse(arraySlice);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;

            foreach (JsonElement el in doc.RootElement.EnumerateArray())
            {
                string? big = el.TryGetProperty("bigpic", out JsonElement bp) && bp.ValueKind == JsonValueKind.String
                    ? bp.GetString()
                    : null;
                if (string.IsNullOrEmpty(big)) continue;

                string? title = el.TryGetProperty("title", out JsonElement tt) && tt.ValueKind == JsonValueKind.String
                    ? tt.GetString()
                    : null;
                string? link = el.TryGetProperty("link", out JsonElement lk) && lk.ValueKind == JsonValueKind.String
                    ? lk.GetString()
                    : null;
                items.Add(new CarouselItem(title, big, link ?? string.Empty));
            }
        }
        catch
        {
            // Fallback to regex field extraction if vendor JS contains trailing commas.
            foreach (Match entry in JsSimpleObjectRegex().Matches(arraySlice))
            {
                string obj = entry.Groups[1].Value;
                string? big = TryExtractJsDoubleQuotedField(obj, "bigpic");
                if (string.IsNullOrEmpty(big)) continue;
                string? link = TryExtractJsDoubleQuotedField(obj, "link");
                items.Add(new CarouselItem(null, big, link ?? string.Empty));
            }
        }

        return items;
    }

    private List<SocialItem> ParseTofGlobalSocialJs(string script, string langKey)
    {
        var items = new List<SocialItem>();
        if (string.IsNullOrEmpty(script)) return items;

        int marker = script.IndexOf($"\"{langKey}\"", StringComparison.Ordinal);
        if (marker < 0) return items;

        int braceStart = script.IndexOf('{', marker);
        if (braceStart < 0) return items;

        int braceEnd = FindBalancedObjectEnd(script, braceStart);
        if (braceEnd <= braceStart) return items;

        string block = script.Substring(braceStart, braceEnd - braceStart + 1);
        ReadOnlySpan<(string JsField, string IconKey)> fields =
        [
            ("home", "home"),
            ("Client_discord", "discord"),
            ("Client_x", "x"),
            ("Client_ytb", "youtube"),
            ("Client_fb", "facebook"),
            ("Client_Lounge", "naver")
        ];

        foreach ((string jsField, string iconKey) in fields)
        {
            string? raw = TryExtractJsDoubleQuotedField(block, jsField);
            string? url = NormalizeHttpOrRelativeUrl(raw?.Trim());
            if (string.IsNullOrEmpty(url)) continue;
            string key = PerfectWorldSocialMediaIcons.InferKeyFromUrl(url, iconKey);
            items.Add(new SocialItem(key, url, null, null));
        }

        return items;
    }

    private static string? ExtractJsAssignedArray(string script, string varName)
    {
        if (string.IsNullOrEmpty(script)) return null;
        int idx = script.IndexOf(varName, StringComparison.Ordinal);
        if (idx < 0) return null;

        int eq = script.IndexOf('=', idx + varName.Length);
        if (eq < 0) return null;

        int arrStart = script.IndexOf('[', eq + 1);
        if (arrStart < 0) return null;

        int depth = 0;
        char quote = '\0';
        bool escape = false;
        for (int i = arrStart; i < script.Length; i++)
        {
            char c = script[i];
            if (escape)
            {
                escape = false;
                continue;
            }
            if (quote != '\0')
            {
                if (c == '\\') escape = true;
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') quote = c;
            else if (c == '[') depth++;
            else if (c == ']' && --depth == 0) return script.Substring(arrStart, i - arrStart + 1);
        }

        return null;
    }

    private static string? TryExtractJsDoubleQuotedField(string objText, string fieldName)
    {
        string needle = $"\"{fieldName}\"";
        int idx = objText.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return null;

        int colon = objText.IndexOf(':', idx + needle.Length);
        if (colon < 0) return null;

        int qStart = colon + 1;
        while (qStart < objText.Length && char.IsWhiteSpace(objText[qStart]))
            qStart++;
        if (qStart >= objText.Length || objText[qStart] != '"')
            return null;

        var sb = new System.Text.StringBuilder();
        bool escape = false;
        for (int i = qStart + 1; i < objText.Length; i++)
        {
            char c = objText[i];
            if (escape)
            {
                sb.Append(c);
                escape = false;
                continue;
            }
            if (c == '\\')
            {
                escape = true;
                continue;
            }
            if (c == '"')
                return sb.ToString();
            sb.Append(c);
        }

        return null;
    }

    // 异环 / NTE: a <ul class="ewm-list"> sidebar of <li class="icon-XXX"> entries.
    private List<SocialItem> ParseSocialEwmList(string html, string? pageUrl = null)
    {
        var items = new List<SocialItem>();

        Match list = EwmListRegex().Match(html);
        if (!list.Success)
        {
            return items;
        }

        foreach (Match li in EwmItemRegex().Matches(list.Groups[1].Value))
        {
            string  rawKey = li.Groups[1].Value.Trim();
            string  body   = li.Groups[2].Value;

            Match   hrefMatch = EwmHrefRegex().Match(body);
            if (!hrefMatch.Success) hrefMatch = ShareHrefRegex().Match(body);
            Match   imgMatch  = EwmImgRegex().Match(body);
            Match   tipMatch  = EwmTipRegex().Match(body);

            string? click = hrefMatch.Success ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim(), pageUrl) : null;
            string? img   = imgMatch.Success ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(imgMatch.Groups[1].Value).Trim(), pageUrl) : null;
            string? tip   = tipMatch.Success ? CleanHtmlText(tipMatch.Groups[1].Value) : null;
            string  key   = PerfectWorldSocialMediaIcons.InferKeyFromUrl(click, rawKey);

            items.Add(new SocialItem(key, click, img, tip));
        }

        return items;
    }

    // P5X: a <div class="share-box"><ul> of <li> entries, each carrying a <div class="share-icon share-icon-XXX">
    // plus a float-code-box(-f|-btn) with an optional <a href>, optional QR <img>, and optional <p> tip.
    private List<SocialItem> ParseSocialShareBox(string html, string? pageUrl = null)
    {
        var items = new List<SocialItem>();

        Match box = ShareBoxRegex().Match(html);
        if (!box.Success)
        {
            return items;
        }

        foreach (Match li in ShareItemRegex().Matches(box.Groups[1].Value))
        {
            string body = li.Groups[1].Value;

            Match keyMatch = ShareKeyRegex().Match(body);
            if (!keyMatch.Success)
            {
                continue;
            }

            string rawKey = keyMatch.Groups[1].Value.Trim();

            Match   hrefMatch = ShareHrefRegex().Match(body);
            Match   imgMatch  = EwmImgRegex().Match(body);
            Match   tipMatch  = ShareTipRegex().Match(body);

            string? click = hrefMatch.Success ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim(), pageUrl) : null;
            string? img   = imgMatch.Success ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(imgMatch.Groups[1].Value).Trim(), pageUrl) : null;
            string? tip   = tipMatch.Success ? WebUtility.HtmlDecode(tipMatch.Groups[1].Value).Trim() : null;
            string  key   = PerfectWorldSocialMediaIcons.InferKeyFromUrl(click, rawKey);

            items.Add(new SocialItem(key, click, img, tip));
        }

        return items;
    }

    // Iwplay P5X TW / SEA: <div class="share-box-tw"> containing pairs of <a href><div class="sns_button sns_XXX">
    // followed by a sibling <div class="XXX_float-code-box-f info_float-code-box"> holding a QR <img> and <p class="site_title">.
    private List<SocialItem> ParseSocialShareBoxTw(string html, string pageUrl)
    {
        var items = new List<SocialItem>();

        int startIdx = html.IndexOf("share-box-tw", StringComparison.OrdinalIgnoreCase);
        if (startIdx < 0)
        {
            return items;
        }

        string section = html[startIdx..];
        int scriptIdx = section.IndexOf("<script", StringComparison.OrdinalIgnoreCase);
        if (scriptIdx >= 0)
        {
            section = section[..scriptIdx];
        }

        MatchCollection matches = ShareBoxTwButtonRegex().Matches(section);
        for (int i = 0; i < matches.Count; i++)
        {
            Match current = matches[i];
            int segStart = current.Index + current.Length;
            int segEnd = i + 1 < matches.Count ? matches[i + 1].Index : section.Length;
            string segment = segEnd > segStart ? section[segStart..segEnd] : string.Empty;

            string? click = NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(current.Groups[1].Value).Trim(), pageUrl);
            string  rawKey = current.Groups[2].Value.Trim();
            string  key = PerfectWorldSocialMediaIcons.InferKeyFromUrl(click, rawKey);

            string? img = null;
            Match imgTag = ImgTagRegex().Match(segment);
            if (imgTag.Success)
            {
                Match srcMatch = HtmlAttrSrcRegex().Match(imgTag.Value);
                if (srcMatch.Success)
                {
                    img = NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(srcMatch.Groups[1].Value).Trim(), pageUrl);
                }
            }

            Match tipMatch = ShareBoxTwSiteTitleRegex().Match(segment);
            string? tip = tipMatch.Success ? CleanHtmlText(tipMatch.Groups[1].Value) : null;

            items.Add(new SocialItem(key, click, img, tip));
        }

        return items;
    }

    private List<CarouselItem> ParseInlineSwiperCarousel(string html, string pageUrl)
    {
        var items = new List<CarouselItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string bodyWithoutScripts = ScriptBlockRegex().Replace(html, string.Empty);

        foreach (Match slide in InlineSwiperSlideRegex().Matches(bodyWithoutScripts))
        {
            string body = slide.Groups[1].Value;
            Match imgTag = ImgTagRegex().Match(body);
            if (!imgTag.Success) continue;

            Match srcMatch = HtmlAttrSrcRegex().Match(imgTag.Value);
            string rawSrc = srcMatch.Success ? WebUtility.HtmlDecode(srcMatch.Groups[1].Value).Trim() : string.Empty;
            if (string.IsNullOrEmpty(rawSrc) ||
                rawSrc.IndexOfAny(['\'', '+', '{', '}']) >= 0)
            {
                continue;
            }

            string? img = NormalizeHttpOrRelativeUrl(rawSrc, pageUrl);
            if (string.IsNullOrEmpty(img)) continue;

            Match hrefMatch = HtmlAttrHrefRegex().Match(body);
            string link = hrefMatch.Success
                ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim(), pageUrl) ?? string.Empty
                : string.Empty;

            if (!seen.Add(img + "|" + link)) continue;

            Match altMatch = HtmlAttrAltRegex().Match(imgTag.Value);
            string title = altMatch.Success ? CleanHtmlText(altMatch.Groups[1].Value) : string.Empty;
            if (title == "...") title = string.Empty;

            items.Add(new CarouselItem(title, img, link));
        }

        return items;
    }

    private List<CarouselItem> ParseCarousel(string js, string carouselKey)
    {
        var items = new List<CarouselItem>();

        string? jsonObject = ExtractJsonObjectContainingKey(js, carouselKey);
        if (string.IsNullOrEmpty(jsonObject))
        {
            return items;
        }

        using var doc = JsonDocument.Parse(jsonObject);
        if (!doc.RootElement.TryGetProperty(carouselKey, out JsonElement lb1) ||
            lb1.ValueKind != JsonValueKind.Array)
        {
            return items;
        }

        foreach (JsonElement el in lb1.EnumerateArray())
        {
            string? big = el.TryGetProperty("bigpic", out JsonElement bp) && bp.ValueKind == JsonValueKind.String
                ? bp.GetString()
                : null;
            if (string.IsNullOrEmpty(big))
            {
                continue;
            }

            string? title = el.TryGetProperty("title", out JsonElement tt) && tt.ValueKind == JsonValueKind.String
                ? tt.GetString()
                : null;
            string? link = el.TryGetProperty("link", out JsonElement lk) && lk.ValueKind == JsonValueKind.String
                ? lk.GetString()
                : null;
            items.Add(new CarouselItem(title, big, link ?? string.Empty));
        }

        return items;
    }

    /// <summary>
    ///     Extracts the balanced JSON object literal containing <paramref name="carouselKey"/> using a string-aware
    ///     brace-depth scan, avoiding truncation/over-capture when a JS file declares multiple object variables.
    /// </summary>
    private static string? ExtractJsonObjectContainingKey(string script, string carouselKey)
    {
        if (string.IsNullOrEmpty(script)) return null;

        int pos = 0;
        while (pos < script.Length)
        {
            int start = script.IndexOf('{', pos);
            if (start < 0) return null;

            int end = FindBalancedObjectEnd(script, start);
            if (end <= start) return null;

            ReadOnlySpan<char> slice = script.AsSpan(start, end - start + 1);
            if (slice.Contains(carouselKey.AsSpan(), StringComparison.Ordinal))
            {
                return slice.ToString();
            }

            pos = end + 1;
        }

        return null;
    }

    private static int FindBalancedObjectEnd(string text, int objectStart)
    {
        int depth = 0;
        bool inString = false;
        bool escape = false;

        for (int i = objectStart; i < text.Length; i++)
        {
            char c = text[i];
            if (escape)
            {
                escape = false;
                continue;
            }

            if (inString)
            {
                if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }

        return -1;
    }

    private List<CarouselItem> ParseTaiwanCarousel(string html, DateTimeOffset now)
    {
        var items = new List<CarouselItem>();
        CarouselItem? fallbackActive = null;
        CarouselItem? fallbackLast = null;

        foreach (Match div in TaiwanCarouselItemRegex().Matches(html))
        {
            string attrs = div.Groups[1].Value;
            string body = div.Groups[2].Value;

            Match anchor = ShareHrefRegex().Match(body);
            Match imgTag = ImgTagRegex().Match(body);
            if (!anchor.Success || !imgTag.Success) continue;

            string? link = NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(anchor.Groups[1].Value).Trim());
            Match srcMatch = HtmlAttrSrcRegex().Match(imgTag.Value);
            string? img = srcMatch.Success
                ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(srcMatch.Groups[1].Value).Trim())
                : null;
            if (string.IsNullOrEmpty(link) || string.IsNullOrEmpty(img)) continue;

            Match altMatch = HtmlAttrAltRegex().Match(imgTag.Value);
            string title = altMatch.Success ? CleanHtmlText(altMatch.Groups[1].Value) : string.Empty;
            if (title == "...") title = string.Empty;

            var candidate = new CarouselItem(title, img, link);
            fallbackLast = candidate;
            if (fallbackActive == null && attrs.Contains("active", StringComparison.OrdinalIgnoreCase))
            {
                fallbackActive = candidate;
            }

            Match onMatch = HtmlAttrOnRegex().Match(attrs);
            Match offMatch = HtmlAttrOffRegex().Match(attrs);
            if (!onMatch.Success || !offMatch.Success ||
                !TryParseTaiwanDate(onMatch.Groups[1].Value, out DateTimeOffset on) ||
                !TryParseTaiwanDate(offMatch.Groups[1].Value, out DateTimeOffset off) ||
                on > off || now < on || now > off)
            {
                continue;
            }

            items.Add(candidate);
        }

        if (items.Count == 0 && (fallbackActive ?? fallbackLast) is { } fallback)
        {
            items.Add(fallback);
        }

        return items;
    }

    private List<NewsItem> ParseTaiwanNews(string html, LauncherNewsEntryType type)
    {
        var items = new List<NewsItem>();
        var seenLinks = new HashSet<string>(StringComparer.Ordinal);

        // Prefer <li> blocks so we can pair each anchor with its sibling date/time element.
        MatchCollection blocks = GenericLiRegex().Matches(html);
        if (blocks.Count > 0)
        {
            foreach (Match li in blocks)
            {
                TryAddTaiwanNewsFromFragment(li.Groups[1].Value, type, seenLinks, items);
            }
        }

        if (items.Count == 0)
        {
            TryAddTaiwanNewsFromFragment(html, type, seenLinks, items);
        }

        return items;
    }

    private void TryAddTaiwanNewsFromFragment(
        string fragment,
        LauncherNewsEntryType type,
        HashSet<string> seenLinks,
        List<NewsItem> items)
    {
        string? expectedHost = Uri.TryCreate(_config.NewsLinkBaseUrl, UriKind.Absolute, out Uri? baseUri)
            ? baseUri.Host
            : null;

        foreach (Match anchor in TaiwanNewsAnchorRegex().Matches(fragment))
        {
            string openAttrs = anchor.Groups[1].Value;
            string innerHtml = anchor.Groups[2].Value;

            Match hrefMatch = HtmlAttrHrefRegex().Match(openAttrs);
            if (!hrefMatch.Success) continue;

            string? link = NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim());
            if (string.IsNullOrEmpty(link) ||
                !Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) ||
                string.IsNullOrEmpty(expectedHost) ||
                !string.Equals(uri.Host, expectedHost, StringComparison.OrdinalIgnoreCase) ||
                !TaiwanNewsViewPathRegex().IsMatch(uri.AbsolutePath) ||
                !seenLinks.Add(link))
            {
                continue;
            }

            string title = string.Empty;
            Match headingMatch = TaiwanNewsHeadingRegex().Match(innerHtml);
            if (headingMatch.Success) title = CleanHtmlText(headingMatch.Groups[2].Value);
            if (string.IsNullOrEmpty(title))
            {
                Match titleAttr = HtmlAttrTitleRegex().Match(openAttrs);
                if (titleAttr.Success) title = CleanHtmlText(titleAttr.Groups[1].Value);
            }
            if (string.IsNullOrEmpty(title)) title = CleanHtmlText(innerHtml);
            if (string.IsNullOrEmpty(title)) continue;

            Match dateMatch = TaiwanNewsDateRegex().Match(fragment);
            string date = dateMatch.Success ? CleanHtmlText(dateMatch.Groups[2].Value) : string.Empty;
            items.Add(new NewsItem(title, link, date, type));
        }
    }

    private static bool TryParseTaiwanDate(string value, out DateTimeOffset result)
    {
        string trimmed = value.Trim();
        if (DateTime.TryParseExact(
                trimmed,
                ["yyyy/MM/dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime parsed))
        {
            result = new DateTimeOffset(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), TimeSpan.FromHours(8));
            return true;
        }

        result = default;
        return false;
    }

    private string? NormalizeHttpOrRelativeUrl(string? value, string? basePageUrl = null)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.StartsWith('#') ||
            value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string resolved = AbsolutizeUrl(value, basePageUrl);
        return Uri.TryCreate(resolved, UriKind.Absolute, out Uri? uri) &&
               uri.Scheme is "http" or "https" &&
               string.IsNullOrEmpty(uri.UserInfo)
            ? uri.AbsoluteUri
            : null;
    }

    private static string CleanHtmlText(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        string stripped = HtmlTagRegex().Replace(raw, " ");
        string decoded = WebUtility.HtmlDecode(stripped).Trim();
        return WhitespaceCollapseRegex().Replace(decoded, " ");
    }

    private string AbsolutizeUrl(string href, string? basePageUrl = null)
    {
        if (string.IsNullOrEmpty(href))
        {
            return string.Empty;
        }

        if (Uri.TryCreate(href, UriKind.Absolute, out Uri? abs))
        {
            return abs.AbsoluteUri;
        }

        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            return "https:" + href;
        }

        if (!string.IsNullOrEmpty(basePageUrl) &&
            Uri.TryCreate(basePageUrl, UriKind.Absolute, out Uri? pageUri) &&
            Uri.TryCreate(pageUri, href, out Uri? pageRel))
        {
            return pageRel.AbsoluteUri;
        }

        if (Uri.TryCreate(new Uri(_config.NewsLinkBaseUrl.TrimEnd('/') + "/"), href, out Uri? rel))
        {
            return rel.AbsoluteUri;
        }

        return _config.NewsLinkBaseUrl.TrimEnd('/') + "/" + href.TrimStart('/');
    }

    private static void InitializeEmpty(out nint handle, out int count, out bool isDisposable, out bool isAllocated)
    {
        handle       = nint.Zero;
        count        = 0;
        isDisposable = false;
        isAllocated  = false;
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        ApiResponseHttpClient?.Dispose();
        base.Dispose();
    }

    private readonly record struct NewsItem(string Title, string Url, string Date, LauncherNewsEntryType Type);

    private readonly record struct CarouselItem(string? Title, string Image, string Link);

    private readonly record struct SocialItem(string Key, string? ClickUrl, string? QrImage, string? Tip);

    [GeneratedRegex(@"class=""[^""]*\bnews[-_]cont\b[^""]*""[^>]*>(?:(?!</div|<ul).)*?<ul[^>]*>(.*?)</ul>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NewsContRegex();

    [GeneratedRegex(@"<ul[^>]*class=""[^""]*\bnews[-_]tab\b[^""]*""[^>]*>(.*?)</ul>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NewsTabListRegex();

    [GeneratedRegex(@"([0-9]{2,4}[/.-][0-9]{1,2}(?:[/.-][0-9]{1,2})?)")]
    private static partial Regex TrailingDateRegex();

    [GeneratedRegex(@"<div[^>]*class=""[^""]*\bnavBar\b[^""]*""[^>]*>(.*?)</div>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NavBarRegex();

    [GeneratedRegex(@"\{([^{}]*)\}", RegexOptions.Singleline)]
    private static partial Regex JsSimpleObjectRegex();

    [GeneratedRegex(@"/(20[0-9]{2})([01][0-9])([0-3][0-9])/")]
    private static partial Regex UrlYyyyMmDdRegex();

    [GeneratedRegex(@"<li[^>]*>(.*?)</li>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex GenericLiRegex();

    [GeneratedRegex(@"<a\s+[^>]*href=""([^""]+)""[^>]*>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex GenericAnchorRegex();

    [GeneratedRegex(@"<span[^>]*>(.*?)</span>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex GenericSpanRegex();

    [GeneratedRegex(@"<ul[^>]*class=""[^""]*\bewm-list\b[^""]*""[^>]*>(.*?)</ul>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex EwmListRegex();

    [GeneratedRegex(@"<li[^>]*class=""[^""]*\bicon-([a-zA-Z0-9_-]+)[^""]*""[^>]*>(.*?)</li>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex EwmItemRegex();

    [GeneratedRegex(@"setNewsBanner\s*\(\s*['""\s]*(lb1_[a-z]+)['""\s]*\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex SetNewsBannerKeyRegex();

    [GeneratedRegex(@"<div\b([^>]*\bclass\s*=\s*""[^""]*\bcarousel-item\b[^""]*""[^>]*)>(.*?)</div>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TaiwanCarouselItemRegex();

    [GeneratedRegex(@"\bon\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrOnRegex();

    [GeneratedRegex(@"\boff\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrOffRegex();

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ImgTagRegex();

    [GeneratedRegex(@"\bsrc\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrSrcRegex();

    [GeneratedRegex(@"\balt\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrAltRegex();

    [GeneratedRegex(@"\bhref\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrHrefRegex();

    [GeneratedRegex(@"\btitle\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlAttrTitleRegex();

    [GeneratedRegex(@"<a\b([^>]*\bhref\s*=\s*""[^""]*/news/(?:[a-zA-Z-]+/)?view/[^""]*""[^>]*)>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TaiwanNewsAnchorRegex();

    [GeneratedRegex(@"^/news/(?:[a-zA-Z-]+/)?view/", RegexOptions.IgnoreCase)]
    private static partial Regex TaiwanNewsViewPathRegex();

    [GeneratedRegex(@"<([a-zA-Z0-9]+)\b[^>]*\bclass\s*=\s*""[^""]*\b(?:intelSlideTit|latestnews-title|tt)\b[^""]*""[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TaiwanNewsHeadingRegex();

    [GeneratedRegex(@"<([a-zA-Z0-9]+)\b[^>]*\bclass\s*=\s*""[^""]*(?:time|date)[^""]*""[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TaiwanNewsDateRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceCollapseRegex();

    [GeneratedRegex(@"class=""ewm-title""\s+href=""([^""]+)""")]
    private static partial Regex EwmHrefRegex();

    [GeneratedRegex(@"<img[^>]+src=""([^""]+)""")]
    private static partial Regex EwmImgRegex();

    [GeneratedRegex(@"class=""ewm-tip"">([^<]*)<")]
    private static partial Regex EwmTipRegex();

    // --- P5X (BdNewsShareBox) & Iwplay P5X (share-box-tw) ---

    [GeneratedRegex(@"<div\s+class=""hd""[^>]*>\s*<ul[^>]*>(.*?)</ul>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex BdNewsHdRegex();

    [GeneratedRegex(@"<div class=""bd news"">(.*?)</div>", RegexOptions.Singleline)]
    private static partial Regex BdNewsRegex();

    [GeneratedRegex(@"<ul[^>]*>(.*?)</ul>", RegexOptions.Singleline)]
    private static partial Regex BdNewsUlRegex();

    [GeneratedRegex(@"<a\s+href=""([^""]+)""[^>]*title=""([^""]*)""[^>]*>\s*<span[^>]*class=""date""[^>]*>([^<]*)</span>", RegexOptions.Singleline)]
    private static partial Regex BdNewsItemRegex();

    [GeneratedRegex(@"<div class=""share-box"">\s*<ul>(.*?)</ul>", RegexOptions.Singleline)]
    private static partial Regex ShareBoxRegex();

    [GeneratedRegex(@"<li>(.*?)</li>", RegexOptions.Singleline)]
    private static partial Regex ShareItemRegex();

    [GeneratedRegex(@"\bshare-icon(?:-|\s+)(?!box\b)([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ShareKeyRegex();

    [GeneratedRegex(@"<a\b[^>]*\bhref\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ShareHrefRegex();

    [GeneratedRegex(@"<(?:p|span)>([^<]+)</(?:p|span)>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ShareTipRegex();

    [GeneratedRegex(@"<a\b[^>]*\bhref\s*=\s*""([^""]+)""[^>]*>\s*<div\b[^>]*\bclass\s*=\s*""[^""]*\bsns_(?!button\b)([a-zA-Z0-9_-]+)\b[^""]*""[^>]*>\s*</div>\s*</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ShareBoxTwButtonRegex();

    [GeneratedRegex(@"<p\b[^>]*\bclass\s*=\s*""[^""]*\bsite_title\b[^""]*""[^>]*>(.*?)</p>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ShareBoxTwSiteTitleRegex();

    [GeneratedRegex(@"<div\b[^>]*\bclass\s*=\s*""[^""]*\bswiper-slide\b[^""]*""[^>]*>(.*?)</div>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex InlineSwiperSlideRegex();

    [GeneratedRegex(@"<script\b[^>]*>.*?</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptBlockRegex();
}
