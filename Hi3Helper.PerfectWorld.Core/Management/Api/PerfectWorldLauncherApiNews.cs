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

        // News + social media come from a single HTML page.
        try
        {
            string html = await ApiResponseHttpClient.GetStringAsync(newsPageUrl, token).ConfigureAwait(false);
            _newsItems   = ParseNews(html);
            _socialItems = ParseSocial(html);

            if (_config.DetectBannerCarouselKeyFromHtml)
            {
                Match keyMatch = SetNewsBannerKeyRegex().Match(html);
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
                _socialItems = ParseSocialEwmList(pageHtml);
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

    // 异环 / NTE: three separate <div class="news-cont"><ul> blocks (Info / Notice / Event).
    private List<NewsItem> ParseNewsNewsCont(string html)
    {
        var items = new List<NewsItem>();

        MatchCollection blocks = NewsContRegex().Matches(html);
        for (int b = 0; b < blocks.Count; b++)
        {
            // Blocks are rendered in a fixed order: 新闻 (Info) / 公告 (Notice) / 活动 (Event).
            LauncherNewsEntryType type = b switch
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
                MatchCollection spans = GenericSpanRegex().Matches(body);
                string date = spans.Count > 0 ? CleanHtmlText(spans[^1].Groups[1].Value) : string.Empty;
                items.Add(new NewsItem(title, AbsolutizeUrl(href), date, type));
            }
        }

        return items;
    }

    // P5X: one <div class="bd news"> holding three <ul> blocks (Info / Notice / Event). Each item is
    // <li><a href="URL " title="FULL TITLE"><span class="date">MM/DD</span><p>truncated</p></a></li>,
    // so the full title lives in the title attribute and the href carries a trailing space to trim.
    private List<NewsItem> ParseNewsBdNews(string html)
    {
        var items = new List<NewsItem>();

        Match block = BdNewsRegex().Match(html);
        if (!block.Success)
        {
            return items;
        }

        MatchCollection uls = BdNewsUlRegex().Matches(block.Groups[1].Value);
        for (int b = 0; b < uls.Count; b++)
        {
            LauncherNewsEntryType type = b switch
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

    private List<SocialItem> ParseSocial(string html)
    {
        return _config.Layout == PerfectWorldNewsLayout.BdNewsShareBox
            ? ParseSocialShareBox(html)
            : ParseSocialEwmList(html);
    }

    // 异环 / NTE: a <ul class="ewm-list"> sidebar of <li class="icon-XXX"> entries.
    private List<SocialItem> ParseSocialEwmList(string html)
    {
        var items = new List<SocialItem>();

        Match list = EwmListRegex().Match(html);
        if (!list.Success)
        {
            return items;
        }

        foreach (Match li in EwmItemRegex().Matches(list.Groups[1].Value))
        {
            string  key  = li.Groups[1].Value.Trim();
            string  body = li.Groups[2].Value;

            Match   hrefMatch = EwmHrefRegex().Match(body);
            if (!hrefMatch.Success) hrefMatch = ShareHrefRegex().Match(body);
            Match   imgMatch  = EwmImgRegex().Match(body);
            Match   tipMatch  = EwmTipRegex().Match(body);

            string? click = hrefMatch.Success ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim()) : null;
            string? img   = imgMatch.Success ? NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(imgMatch.Groups[1].Value).Trim()) : null;
            string? tip   = tipMatch.Success ? CleanHtmlText(tipMatch.Groups[1].Value) : null;

            items.Add(new SocialItem(key, click, img, tip));
        }

        return items;
    }

    // P5X: a <div class="share-box"><ul> of <li> entries, each carrying a <div class="share-icon share-icon-XXX">
    // plus a float-code-box(-f|-btn) with an optional <a href>, optional QR <img>, and optional <p> tip.
    private List<SocialItem> ParseSocialShareBox(string html)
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

            string key = keyMatch.Groups[1].Value.Trim();

            Match   hrefMatch = ShareHrefRegex().Match(body);
            Match   imgMatch  = EwmImgRegex().Match(body);
            Match   tipMatch  = ShareTipRegex().Match(body);

            string? click = hrefMatch.Success ? WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim() : null;
            string? img   = imgMatch.Success ? imgMatch.Groups[1].Value.Trim() : null;
            string? tip   = tipMatch.Success ? WebUtility.HtmlDecode(tipMatch.Groups[1].Value).Trim() : null;

            items.Add(new SocialItem(key, click, img, tip));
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
        foreach (Match div in TaiwanCarouselItemRegex().Matches(html))
        {
            string attrs = div.Groups[1].Value;
            string body = div.Groups[2].Value;

            Match onMatch = HtmlAttrOnRegex().Match(attrs);
            Match offMatch = HtmlAttrOffRegex().Match(attrs);
            if (!onMatch.Success || !offMatch.Success ||
                !TryParseTaiwanDate(onMatch.Groups[1].Value, out DateTimeOffset on) ||
                !TryParseTaiwanDate(offMatch.Groups[1].Value, out DateTimeOffset off) ||
                on > off || now < on || now > off)
            {
                continue;
            }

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

            items.Add(new CarouselItem(title, img, link));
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
        foreach (Match anchor in TaiwanNewsAnchorRegex().Matches(fragment))
        {
            string openAttrs = anchor.Groups[1].Value;
            string innerHtml = anchor.Groups[2].Value;

            Match hrefMatch = HtmlAttrHrefRegex().Match(openAttrs);
            if (!hrefMatch.Success) continue;

            string? link = NormalizeHttpOrRelativeUrl(WebUtility.HtmlDecode(hrefMatch.Groups[1].Value).Trim());
            if (string.IsNullOrEmpty(link) ||
                !Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) ||
                !string.Equals(uri.Host, "nte.iwplay.com.tw", StringComparison.OrdinalIgnoreCase) ||
                !uri.AbsolutePath.StartsWith("/news/view/", StringComparison.Ordinal) ||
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

    private string? NormalizeHttpOrRelativeUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.StartsWith('#') ||
            value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string resolved = AbsolutizeUrl(value);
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

    private string AbsolutizeUrl(string href)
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

    [GeneratedRegex(@"class=""[^""]*\bnews-cont\b[^""]*""[^>]*>\s*<ul[^>]*>(.*?)</ul>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex NewsContRegex();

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

    [GeneratedRegex(@"<a\b([^>]*\bhref\s*=\s*""[^""]*/news/view/[^""]*""[^>]*)>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TaiwanNewsAnchorRegex();

    [GeneratedRegex(@"<([a-zA-Z0-9]+)\b[^>]*\bclass\s*=\s*""[^""]*(?:intelSlideTit|latestnews-title)[^""]*""[^>]*>(.*?)</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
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

    // --- P5X (BdNewsShareBox) ---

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

    [GeneratedRegex(@"share-icon-([a-zA-Z0-9]+)")]
    private static partial Regex ShareKeyRegex();

    [GeneratedRegex(@"<a\s+href=""([^""]+)""")]
    private static partial Regex ShareHrefRegex();

    [GeneratedRegex(@"<p>([^<]*)</p>", RegexOptions.Singleline)]
    private static partial Regex ShareTipRegex();
}
