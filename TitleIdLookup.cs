// Title ID -> official Nintendo store metadata lookup for NupEditor.
// Strategy (button-triggered, no automatic network access):
//   1) QueryOfficial(): ec.nintendo.com/apps/{TID}/{REGION} in parallel across US/GB/JP/HK,
//      plus the official Nintendo store search index (exact match only) for publisher /
//      nsuid / square icon, plus parallel download of official icons. This is the default path.
//   2) If and only if all 4 official stores fail, the UI asks whether to use fallback
//      interfaces; QueryCandidates() then queries TitleDB + official store index
//      in parallel, collects all approximate hits (with icons), and lets the user pick one.
// Any failure degrades gracefully without blocking edits.
// Preferred display name / publisher order: HK -> US -> GB (Europe) -> JP.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NupEditor;

public sealed class OnlineMeta
{
    public string TitleId;
    public string Publisher;
    public string NsuId;
    public byte[] IconJpeg;
    public string IconSource;
    public string[] Languages;
    // NACP language slot index -> official localized name / publisher
    public Dictionary<int, string> LangNames = new();
    public Dictionary<int, string> LangPublishers = new();
    // Slots confirmed by official Nintendo sources (eShop regional pages / official store index).
    // TitleDB-only names are not treated as proof of official language support.
    public HashSet<int> OfficialSlots = new();
    public List<string> Sources = new();
    public string IconUrl;                 // primary square icon URL (Algolia)
    public string FallbackIconUrl;         // TitleDB HOME icon URL
    public string PageIconUrl;             // official eShop product image (last-resort icon)
}

// One candidate result from the fallback interfaces (official store index / TitleDB).
public sealed class LookupCandidate
{
    public string Title;
    public string Publisher;
    public string NsuId;
    public string Source;
    public string[] IconUrls = Array.Empty<string>();
    public double Score;
    public string Query;
    public string[] Languages = Array.Empty<string>();
    public byte[] IconJpeg;
    public string IconSource;
    public bool ExactMatch;
    public string Display =>
        (Title ?? L10n.T("(无名)")) + (string.IsNullOrEmpty(Publisher) ? "" : "  |  " + Publisher)
        + "  |  " + Source + (ExactMatch ? L10n.T("（精确匹配）") : "")
        + (string.IsNullOrEmpty(NsuId) ? "" : "  |  nsuid=" + NsuId);
}

public sealed class LookupResult
{
    public bool OfficialOk;                // 4 个官方 eShop 区域中至少一个返回了名称
    public OnlineMeta Official = new OnlineMeta();
    public List<string> OfficialNames = new();
}

public static class TitleIdLookup
{
    private const string AlgoliaUrl =
        "https://u3b6gr4ua3-dsn.algolia.net/1/indexes/store_all_products_en_us";
    private const string AlgoliaApp = "U3B6GR4UA3";
    // Public search-only key embedded in Nintendo's official store front end.
    private const string AlgoliaKey = "a29c6927638bfd8cee23993e51e721c9";
    private const int SquareSize = 384;
    // Any server that does not answer within 20s is treated as unreachable and skipped.
    private const int ServerTimeoutSeconds = 20;

    // www.nintendo.com's HTTP/2 path often stalls behind proxies (10s+ TTFB / timeouts),
    // while HTTP/1.1 responds much faster in the same environment. Force HTTP/1.1 +
    // standard decompression, and follow the system proxy just like a browser does.
    private static readonly HttpClient Http = new HttpClient(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        UseProxy = true,
        UseCookies = false,
    })
    {
        DefaultRequestVersion = HttpVersion.Version11,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        Timeout = TimeSpan.FromSeconds(ServerTimeoutSeconds + 2),
    };

    static TitleIdLookup()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 NupEditor/1.0");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
    }

    public static ulong? ParseTitleId(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string v = s.Trim();
        if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) v = v.Substring(2);
        if (v.Length != 16 || !Regex.IsMatch(v, "^[0-9a-fA-F]{16}$")) return null;
        return ulong.Parse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    // 兼容旧调用：只走官方 4 个 eShop（并行），不自动查询候选接口
    public static OnlineMeta Lookup(ulong tid, Action<string> log) => QueryOfficial(tid, log).Official;

    // 从更新补丁 (0x04...) 或 DLC (0x05...) 的 Title ID 推导对应游戏本体 (0x01...) 的 Title ID。
    // Switch 规则：最高字节 04/05 → 01，低 12 位（补丁/扩展编号）清零，中间产品码保持不变；
    // 例如 0400E95004038001 → 0100E95004038000（《异度神剑 2》）。
    public static bool TryDeriveBaseTitleId(ulong tid, out ulong baseId)
    {
        baseId = 0;
        ulong norm = tid & ~0x800UL; // 清除 0x800 标志位
        ulong kind = norm >> 56;
        if (kind != 0x04 && kind != 0x05) return false;
        if ((norm & 0xFFF) == 0) return false;
        ulong candidate = (norm & 0x00FFFFFFFFFFF000UL) | 0x0100000000000000UL;
        if (candidate == tid) return false;
        baseId = candidate;
        return true;
    }

    // 阶段 1：并行查询 4 个任天堂官方 eShop 区域；若输入是更新/DLC ID 且全部未命中，
    // 自动回退到对应游戏本体 Title ID 再查一次（官方商店只按本体 ID 收录商品）。
    public static LookupResult QueryOfficial(ulong tid, Action<string> log)
    {
        void Say(string s) => log?.Invoke(s);
        var res = QueryOfficialCore(tid, log);
        if (res.OfficialOk) return res;
        if (TryDeriveBaseTitleId(tid, out ulong baseId))
        {
            Say(L10n.T("  检测到更新/DLC Title ID {0}，尝试对应游戏本体 {1}…", L10n.Fmt((tid), "X16"), L10n.Fmt((baseId), "X16")));
            var fallback = QueryOfficialCore(baseId, log);
            if (fallback.OfficialOk)
            {
                Say(L10n.T("  已按本体 Title ID {0} 取得官方信息", L10n.Fmt((baseId), "X16")));
                return fallback;
            }
            Say(L10n.T("  本体 Title ID {0} 也未返回官方信息", L10n.Fmt((baseId), "X16")));
        }
        Say(L10n.T("  4 个任天堂官方商店均未返回信息"));
        return res;
    }

    // 阶段 1 核心：并行查询 4 个任天堂官方 eShop 区域，并并行下载官方图标
    private static LookupResult QueryOfficialCore(ulong tid, Action<string> log)
    {
        void Say(string s) => log?.Invoke(s);
        string hex = tid.ToString("X16");
        var m = new OnlineMeta { TitleId = hex };
        var res = new LookupResult();
        var pages = new ConcurrentDictionary<string, PageInfo>();
        var finalUrls = new ConcurrentDictionary<string, string>();
        var regionSlots = new (string Region, int Slot)[]
        {
            ("US", 0),   // en-US
            ("GB", 1),   // en-GB (Europe)
            ("JP", 2),   // ja
            ("HK", 13),  // zh-TW (Hong Kong, China store)
        };
        Say(L10n.T("查询 Title ID {0}（4 个任天堂官方商店并行）…", (hex)));
        var tasks = regionSlots.Select(async rs =>
        {
            string url = $"https://ec.nintendo.com/apps/{hex}/{rs.Region}";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ServerTimeoutSeconds));
            try
            {
                var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false);
                string finalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? url;
                if (!resp.IsSuccessStatusCode)
                {
                    Say(L10n.T("  官方商店 {0}: HTTP {1}", (rs.Region), ((int)resp.StatusCode)));
                    return;
                }
                string html = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var page = ParseOfficialPage(html);
                if (string.IsNullOrEmpty(page.Name))
                {
                    Say(L10n.T("  官方商店 {0}: 未解析到游戏名", (rs.Region)));
                    return;
                }
                pages[rs.Region] = page;
                finalUrls[rs.Region] = finalUrl;
                Say(L10n.T("  官方商店 {0}: {1}", (rs.Region), (page.Name))
                    + (string.IsNullOrEmpty(page.Publisher) ? "" : L10n.T(" | 发行商={0}", (page.Publisher))));
            }
            catch (OperationCanceledException)
            {
                Say(L10n.T("  官方商店 {0}: 超过 {1} 秒未返回，已跳过", (rs.Region), (ServerTimeoutSeconds)));
            }
            catch (Exception ex) { Say(L10n.T("  官方商店 {0} 不可用（{1}）", (rs.Region), (ex.GetType().Name))); }
        }).ToArray();

        Task.WaitAll(tasks);

        // Merge in fixed priority order (HK -> US -> GB/Europe -> JP) so the default
        // display name and publisher never depend on which HTTP request finished first.
        var priority = new (string Region, int Slot)[]
        {
            ("HK", 13), ("US", 0), ("GB", 1), ("JP", 2),
        };
        foreach (var ps in priority)
        {
            if (!pages.TryGetValue(ps.Region, out var page)) continue;
            m.LangNames[ps.Slot] = page.Name;
            m.OfficialSlots.Add(ps.Slot);
            if (string.IsNullOrEmpty(m.Publisher) && !string.IsNullOrEmpty(page.Publisher))
                m.Publisher = page.Publisher;
            if (string.IsNullOrEmpty(m.PageIconUrl) && !string.IsNullOrEmpty(page.ImageUrl))
                m.PageIconUrl = page.ImageUrl;
            if (m.Languages == null && page.Languages.Length > 0)
                m.Languages = page.Languages;
            string nsuid = ExtractNsuid(finalUrls[ps.Region]);
            if (!string.IsNullOrEmpty(nsuid)) m.NsuId = nsuid;
            AddSource(m, "eShop/" + ps.Region);
        }

        res.Official = m;
        res.OfficialOk = m.LangNames.Count > 0;
        res.OfficialNames = m.LangNames.Values.Distinct().ToList();
        if (!res.OfficialOk) return res;

        // 官方商店搜索索引（任天堂官网前端同源）：用官方页面返回的精确名称 / nsuid / 商品路径
        // 精确匹配，只用来补齐页面常缺的发行商、nsuid 与 384×384 官方方图，绝不引入近似游戏。
        var officialNames = new[] { "US", "GB", "HK", "JP" }
            .Where(k => pages.ContainsKey(k)).Select(k => pages[k].Name).ToArray();
        var officialPaths = new HashSet<string>(finalUrls.Values.Select(NormalizeStorePath)
            .Where(x => !string.IsNullOrEmpty(x)), StringComparer.OrdinalIgnoreCase);
        var indexHit = QueryOfficialIndexExact(officialNames, m.NsuId, officialPaths, Say);
        if (indexHit.HasValue)
        {
            var h = indexHit.Value;
            if (string.IsNullOrEmpty(m.Publisher)) m.Publisher = GetStr(h, "softwarePublisher");
            if (string.IsNullOrEmpty(m.NsuId)) m.NsuId = GetStr(h, "nsuid");
            string sq = SquareUrl(h);
            if (!string.IsNullOrEmpty(sq)) m.IconUrl = sq;
            string officialTitle = GetStr(h, "title");
            if (!string.IsNullOrEmpty(officialTitle))
            {
                // US/GB 页面被跳过时，用官方索引的英文名补填对应语言槽
                if (!m.LangNames.ContainsKey(0)) { m.LangNames[0] = officialTitle; m.OfficialSlots.Add(0); }
                if (!m.LangNames.ContainsKey(1)) { m.LangNames[1] = officialTitle; m.OfficialSlots.Add(1); }
            }
            AddSource(m, L10n.T("eShop官方索引"));
        }

        // 官方图标并行下载：优先官方方图（与旧版一致），失败再退回各区 eShop 商品图
        var squareCands = new List<(string Url, string Source)>();
        if (!string.IsNullOrEmpty(m.IconUrl))
        {
            squareCands.Add((m.IconUrl, L10n.T("官方商店索引方图")));
            string raw = Regex.Replace(m.IconUrl, @"/c_fill,w_\d+,h_\d+/f_jpg/q_\d+/", "/q_auto/f_auto/");
            if (raw != m.IconUrl) squareCands.Add((raw, L10n.T("官方商店索引方图")));
        }
        m.IconJpeg = FetchIconsParallel(squareCands, Say, out m.IconSource);
        if (m.IconJpeg == null)
        {
            var shopCands = new List<(string Url, string Source)>();
            foreach (string key in new[] { "HK", "US", "GB", "JP" })
                if (pages.TryGetValue(key, out var page) && !string.IsNullOrEmpty(page.ImageUrl))
                    shopCands.Add((page.ImageUrl, L10n.T("eShop/{0} 官方商品图", (key))));
            m.IconJpeg = FetchIconsParallel(shopCands, Say, out m.IconSource);
        }
        if (m.IconJpeg == null) Say(L10n.T("  官方商店图标未获取到（可手动选图）"));
        return res;
    }

    // 任天堂官方商店搜索索引：多个查询词并行请求，仅采纳与官方页面精确匹配的条目
    private static JsonElement? QueryOfficialIndexExact(string[] officialNames, string nsuid,
        HashSet<string> officialPaths, Action<string> say)
    {
        var queries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string n in officialNames)
            if (!string.IsNullOrWhiteSpace(n) && seen.Add(n.Trim())) queries.Add(n.Trim());
        foreach (string n in officialNames)
            foreach (string cand in AlgoliaCandidates(n))
                if (seen.Add(cand)) queries.Add(cand);
        queries = queries.Take(4).ToList();
        if (queries.Count == 0) return null;

        var bag = new ConcurrentBag<JsonElement>();
        var tasks = queries.Select(q => Task.Run(() =>
        {
            string url = AlgoliaUrl + "?query=" + Uri.EscapeDataString(q)
                + "&hitsPerPage=8&x-algolia-application-id=" + AlgoliaApp
                + "&x-algolia-api-key=" + AlgoliaKey;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ServerTimeoutSeconds));
                string json = Http.GetStringAsync(url, cts.Token).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("hits", out var hits)) return;
                foreach (var h in hits.EnumerateArray()) bag.Add(h.Clone());
            }
            catch (OperationCanceledException)
            {
                say?.Invoke(L10n.T("  官方商店索引「{0}」超过 {1} 秒未返回，已跳过", (q), (ServerTimeoutSeconds)));
            }
            catch (Exception ex) { say?.Invoke(L10n.T("  官方商店索引「{0}」不可用（{1}）", (q), (ex.GetType().Name))); }
        })).ToArray();
        Task.WaitAll(tasks);

        var normNames = new HashSet<string>(officialNames.Where(x => !string.IsNullOrEmpty(x))
            .Select(Norm), StringComparer.OrdinalIgnoreCase);
        JsonElement? best = null;
        double bestScore = 0;
        foreach (var h in bag)
        {
            string title = GetStr(h, "title");
            string hitNsuid = GetStr(h, "nsuid");
            string hitUrl = GetStr(h, "url");
            bool nameExact = !string.IsNullOrEmpty(title) && normNames.Contains(Norm(title));
            bool nsuidExact = !string.IsNullOrEmpty(nsuid) &&
                string.Equals(hitNsuid, nsuid, StringComparison.OrdinalIgnoreCase);
            bool urlExact = !string.IsNullOrEmpty(hitUrl) && officialPaths.Contains(NormalizeStorePath(hitUrl));
            if (!nameExact && !nsuidExact && !urlExact) continue;
            double score = (nameExact ? 1.0 : 0) + (nsuidExact ? 2.0 : 0) + (urlExact ? 2.0 : 0);
            if (score > bestScore) { bestScore = score; best = h; }
        }
        if (best.HasValue)
        {
            var h = best.Value;
            say?.Invoke(L10n.T("  官方商店索引: {0}", (GetStr(h, "title")))
                + (string.IsNullOrEmpty(GetStr(h, "softwarePublisher")) ? "" : L10n.T(" | 发行商={0}", (GetStr(h, "softwarePublisher"))))
                + (string.IsNullOrEmpty(GetStr(h, "nsuid")) ? "" : $" | nsuid={GetStr(h, "nsuid")}"));
        }
        else say?.Invoke(L10n.T("  官方商店索引未找到与官方页面精确匹配的条目"));
        return best;
    }

    private static string NormalizeStorePath(string url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        int i = url.IndexOf("/store/", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        return url.Substring(i).TrimEnd('/').ToLowerInvariant();
    }

    // 阶段 2：4 个官方 eShop 全失败后，并行查询候选接口（TitleDB + 商店索引），
    // 返回所有近似候选及其图标，供用户在界面中挑选。
    public static List<LookupCandidate> QueryCandidates(ulong tid, string hintName, Action<string> log)
    {
        void Say(string s) => log?.Invoke(s);
        string hex = tid.ToString("X16");
        var bag = new ConcurrentBag<LookupCandidate>();
        var db = new TitleDbInfo();
        var hintQueries = BuildAlgoliaQueries(hintName);
        Say(L10n.T("候选接口并行查询：TitleDB（Title ID 精确） + {0} 个商店索引查询词…", (hintQueries.Count)));
        var tasks = new List<Task>();
        foreach (string suffix in new[] { "?lang=zh", "" })
            tasks.Add(Task.Run(() => ReadTitleDb(hex + suffix, db, Say)));
        foreach (string q in hintQueries)
            tasks.Add(Task.Run(() => QueryAlgoliaHits(q, bag, Say)));
        Task.WaitAll(tasks.ToArray());

        if (!string.IsNullOrEmpty(db.Name))
        {
            bag.Add(new LookupCandidate
            {
                Title = db.Name, Publisher = db.Publisher, NsuId = db.NsuId,
                Source = L10n.T("TitleDB（Title ID 精确）"), Languages = db.Languages,
                IconUrls = string.IsNullOrEmpty(db.Icon) ? Array.Empty<string>() : new[] { db.Icon },
                ExactMatch = true, Score = 1.0, Query = hex,
            });
            Say(L10n.T("  TitleDB 精确命中: {0}", (db.Name)));
            var more = BuildAlgoliaQueries(db.Name)
                .Where(q => !hintQueries.Contains(q, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (more.Length > 0)
            {
                Say(L10n.T("  用精确名称并行复核商店索引（{0} 个查询词）…", (more.Length)));
                Task.WaitAll(more.Select(q => Task.Run(() => QueryAlgoliaHits(q, bag, Say))).ToArray());
            }
        }
        else Say(L10n.T("  TitleDB 未命中此 Title ID"));

        var list = bag.GroupBy(c => (c.Title?.Trim().ToLowerInvariant(),
                c.Publisher?.Trim().ToLowerInvariant(), c.NsuId ?? ""))
            .Select(g => g.OrderByDescending(c => c.Score).First()).ToList();
        // 若 TitleDB 给出了 nsuid，商店索引命中同一 nsuid 即为精确匹配，优先展示
        if (!string.IsNullOrEmpty(db.NsuId))
            foreach (var c in list)
                if (string.Equals(c.NsuId, db.NsuId, StringComparison.OrdinalIgnoreCase)) c.ExactMatch = true;
        list = list.OrderByDescending(c => c.ExactMatch).ThenByDescending(c => c.Score)
            .Take(12).ToList();
        Say(L10n.T("候选接口共取得 {0} 条候选，并行获取图标…", (list.Count)));
        Task.WaitAll(list.Select(c => Task.Run(() =>
        {
            c.IconJpeg = FetchIconsParallel(c.IconUrls.Select(u => (u, c.Source)), null, out c.IconSource);
        })).ToArray());
        return list;
    }

    private sealed class PageInfo
    {
        public string Name;
        public string Publisher;
        public string ImageUrl;
        public string[] Languages = Array.Empty<string>();
    }

    // Extract clean data from Next.js / React Helmet / JSON-LD eShop pages.
    // og:title on the HK store contains trailing "| 下載版軟體 | 任天堂" — never use it raw.
    private static PageInfo ParseOfficialPage(string html)
    {
        var p = new PageInfo();
        if (string.IsNullOrEmpty(html)) return p;
        if (html.Contains("Error Code", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("could not be found", StringComparison.OrdinalIgnoreCase)) return p;

        // JSON-LD VideoGame block: clean name, author, image, inLanguage.
        // Nintendo US uses "@graph":[...] and "@type":["VideoGame","Product"].
        foreach (Match m in Regex.Matches(html,
            @"<script[^>]+application/ld\+json[^>]*>([\s\S]*?)</script>", RegexOptions.IgnoreCase))
        {
            string raw = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var node = FindVideoGame(doc.RootElement);
                if (node == null) continue;
                var game = node.Value;
                string clean = CleanTitle(GetStr(game, "name"));
                if (string.IsNullOrEmpty(clean)) continue;
                p.Name = clean;
                p.ImageUrl = GetStr(game, "image");
                if (game.TryGetProperty("author", out var a))
                    p.Publisher = a.ValueKind == JsonValueKind.String ? a.GetString()
                                : a.ValueKind == JsonValueKind.Object ? GetStr(a, "name") : null;
                if (game.TryGetProperty("inLanguage", out var langs))
                {
                    if (langs.ValueKind == JsonValueKind.Array)
                        p.Languages = langs.EnumerateArray().Select(x => x.GetString())
                            .Where(x => !string.IsNullOrEmpty(x)).Distinct().ToArray();
                    else if (langs.ValueKind == JsonValueKind.String)
                        p.Languages = new[] { langs.GetString() };
                }
                break;
            }
            catch (JsonException) { /* try next block */ }
        }

        // <meta name="search.publisher"> / <meta name="search.thumbnail"> / <meta name="search.title">
        if (string.IsNullOrEmpty(p.Publisher)) p.Publisher = MetaContent(html, "search.publisher");
        if (string.IsNullOrEmpty(p.ImageUrl)) p.ImageUrl = MetaContent(html, "search.thumbnail");
        if (string.IsNullOrEmpty(p.Name)) p.Name = CleanTitle(MetaContent(html, "search.title"));

        // <title> before og:title: on the UK/GB store og:title is a marketing tagline
        // ("Search for the ultimate paradise, Elysium, in Xenoblade Chronicles 2"),
        // while <title> and <h1> carry the actual game name.
        if (string.IsNullOrEmpty(p.Name))
        {
            var titleTag = Regex.Match(html, @"<title[^>]*>([\s\S]*?)</title>", RegexOptions.IgnoreCase);
            if (titleTag.Success) p.Name = CleanTitle(WebUtility.HtmlDecode(titleTag.Groups[1].Value));
        }

        // og:title before <h1> (some pages have unrendered Vue templates in <h1>)
        if (string.IsNullOrEmpty(p.Name))
        {
            var og = Regex.Match(html,
                @"<meta[^>]+property\s*=\s*[""']og:title[""'][^>]+content\s*=\s*[""']([^""']+)[""']",
                RegexOptions.IgnoreCase);
            if (!og.Success)
                og = Regex.Match(html,
                    @"<meta[^>]+content\s*=\s*[""']([^""']+)[""'][^>]+property\s*=\s*[""']og:title[""']",
                    RegexOptions.IgnoreCase);
            if (og.Success) p.Name = CleanTitle(og.Groups[1].Value);
        }

        // <h1> last (ignore short UI prompts like "請確認設定。" and template placeholders)
        if (string.IsNullOrEmpty(p.Name))
        {
            foreach (Match h in Regex.Matches(html, @"<h1[^>]*>([\s\S]*?)</h1>", RegexOptions.IgnoreCase))
            {
                string t = CleanTitle(WebUtility.HtmlDecode(Regex.Replace(h.Groups[1].Value, "<[^>]+>", " ")));
                if (!string.IsNullOrEmpty(t) && (p.Name == null || t.Length > p.Name.Length)) p.Name = t;
            }
        }

        // Embedded JSON publisher fields (JP store has "c_publisher":"...", "publisher":{"name":"..."})
        if (string.IsNullOrEmpty(p.Publisher))
        {
            var pub = Regex.Match(html, @"""publisher""\s*:\s*\{\s*""name""\s*:\s*""([^""]{1,120})""");
            if (pub.Success) p.Publisher = WebUtility.HtmlDecode(pub.Groups[1].Value);
        }
        if (string.IsNullOrEmpty(p.Publisher))
        {
            var pub = Regex.Match(html, @"""c_publisher""\s*:\s*""([^""]{1,120})""");
            if (pub.Success) p.Publisher = WebUtility.HtmlDecode(pub.Groups[1].Value);
        }
        if (string.IsNullOrEmpty(p.ImageUrl))
        {
            var img = Regex.Match(html, @"""search\.thumbnail"",\s*""\d+"",\s*\{""name"":""search\.thumbnail"",""content"":""([^""]+)""");
            if (img.Success) p.ImageUrl = WebUtility.HtmlDecode(img.Groups[1].Value).Replace("\\u0026", "&");
            else p.ImageUrl = OgContent(html, "og:image");
        }
        return p;
    }

    // Locate a VideoGame node inside JSON-LD, including "@graph" arrays and "@type" arrays.
    private static JsonElement? FindVideoGame(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var found = FindVideoGame(item);
                if (found != null) return found;
            }
            return null;
        }
        if (el.ValueKind != JsonValueKind.Object) return null;
        bool isGame = false;
        if (el.TryGetProperty("@type", out var t))
        {
            if (t.ValueKind == JsonValueKind.String)
                isGame = (t.GetString() ?? "").IndexOf("VideoGame", StringComparison.OrdinalIgnoreCase) >= 0;
            else if (t.ValueKind == JsonValueKind.Array)
                isGame = t.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String &&
                    (x.GetString() ?? "").IndexOf("VideoGame", StringComparison.OrdinalIgnoreCase) >= 0);
        }
        if (isGame) return el;
        foreach (var prop in el.EnumerateObject())
        {
            var found = FindVideoGame(prop.Value);
            if (found != null) return found;
        }
        return null;
    }

    // Strip store boilerplate after | / ｜ / " - ", e.g. "｜下載版軟體｜任天堂",
    // "| Nintendo Store", " - Nintendo Official Site", " | Nintendo UK".
    private static string CleanTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        string t = WebUtility.HtmlDecode(title).Replace("\u00a0", " ").Replace("\u3000", " ").Trim();
        // Unrendered Vue/Next templates such as "{{ pageTitle }}" are not game names.
        if (t.Contains("{{") || t.Contains("}}") || t.Contains("[[") || t.Contains("]]")) return null;
        string[] seps = { "｜", "|", " - ", " – " };
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (string sep in seps)
            {
                int idx = t.LastIndexOf(sep, StringComparison.Ordinal);
                if (idx < 0) continue;
                string tail = t.Substring(idx + sep.Length).Trim();
                if (IsStoreSuffix(tail))
                {
                    t = t.Substring(0, idx).Trim();
                    changed = true;
                }
            }
        }
        // Also strip standalone trailing suffix without separator
        t = Regex.Replace(t,
            L10n.T(@"\s*(?:下載版軟體|下載版|ダウンロード版|Digital Version)\s*(?:[|｜-]\s*任天堂)?\s*$"),
            "", RegexOptions.IgnoreCase).Trim();
        // eShop US title pattern: "<Game> for Nintendo Switch 2"
        t = Regex.Replace(t, @"\s+for\s+Nintendo\s+Switch(?:\s*2)?\s*$", "", RegexOptions.IgnoreCase).Trim();
        // Generic store listing pages are not a game title
        if (Regex.IsMatch(t, L10n.T(@"^(?:遊戲軟體一覽|游戏软件一览|Software List|Games|Nintendo Switch 2 games)$"),
            RegexOptions.IgnoreCase)) return null;
        // Reject marketing taglines used by some regional stores as og:title / <title>
        if (LooksLikeTagline(t)) return null;
        return t.Length >= 1 && t.Length < 0x200 ? t : null;
    }

    // Detect sentence-like promotional copy rather than a game title, e.g.
    // "Search for the ultimate paradise, Elysium, in Xenoblade Chronicles 2".
    private static bool LooksLikeTagline(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        string t = s.Trim();
        int commas = 0;
        foreach (char c in t) if (c == ',') commas++;
        if (t.Length >= 55 && commas >= 2) return true;
        if (commas >= 1 && Regex.IsMatch(t,
            @"^(?:Search for|Embark on|Discover|Experience|Uncover|Journey|Lead|Defy|Unleash|Explore the)\b",
            RegexOptions.IgnoreCase)) return true;
        return false;
    }

    private static bool IsStoreSuffix(string tail)
    {
        if (string.IsNullOrWhiteSpace(tail)) return true;
        string s = tail.Trim();
        return Regex.IsMatch(s,
            L10n.T(@"^(?:任天堂(?:\(香港\)有限公司網站)?|Nintendo(?:\s+Store|\s+Official\s+Site|\s+UK|\s+Co\.?,?\s*Ltd\.?)?|")
            + L10n.T(@"下載版軟體|下載版|ダウンロード版|Digital\s+Version|")
            + @"Nintendo\s+Switch(?:\s+2)?\s+games|Games|"
            + L10n.T(@"Switch\s+2\s+ソフトウェア|软件的详细信息|軟體詳細資訊)$"),
            RegexOptions.IgnoreCase);
    }

    private static string MetaContent(string html, string name)
    {
        var m = Regex.Match(html,
            @"<meta[^>]+name\s*=\s*[""']" + Regex.Escape(name) + @"""[^>]+content\s*=\s*[""']([^""']+)[""']",
            RegexOptions.IgnoreCase);
        if (!m.Success)
            m = Regex.Match(html,
                @"<meta[^>]+content\s*=\s*[""']([^""']+)[""'][^>]+name\s*=\s*[""']" + Regex.Escape(name) + @"""",
                RegexOptions.IgnoreCase);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
    }

    private static string OgContent(string html, string property)
    {
        var m = Regex.Match(html,
            @"<meta[^>]+property\s*=\s*[""']" + Regex.Escape(property) + @"""[^>]+content\s*=\s*[""']([^""']+)[""']",
            RegexOptions.IgnoreCase);
        if (!m.Success)
            m = Regex.Match(html,
                @"<meta[^>]+content\s*=\s*[""']([^""']+)[""'][^>]+property\s*=\s*[""']" + Regex.Escape(property) + @"""",
                RegexOptions.IgnoreCase);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : null;
    }

    private static string ExtractNsuid(string url)
    {
        var m = Regex.Match(url ?? "", @"/(?:titles/|item/software/D?)(\d{10,})", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    // Generate English-friendly Algolia queries from any localized title.
    // "Monster Hunter Stories 3: 命運雙龍（運命の双竜）" -> "Monster Hunter Stories 3"
    private static IEnumerable<string> AlgoliaCandidates(string name)
    {
        if (string.IsNullOrEmpty(name)) yield break;
        string noParen = Regex.Replace(name, @"[（(\[【][^)）\]】]*[)）\]】]", " ");
        foreach (Match m in Regex.Matches(noParen, @"[A-Za-z0-9][A-Za-z0-9\s:&\-'.!?]{3,}"))
        {
            string s = Regex.Replace(m.Value, @"\s+", " ").Trim(' ', '-', ':', ',', '.', '!', '?');
            if (s.Length >= 4) yield return s;
        }
    }

    // 生成英文商店索引查询词（最多 4 个，避免过多请求）
    private static List<string> BuildAlgoliaQueries(string hintName)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(hintName) && seen.Add(hintName.Trim())) list.Add(hintName.Trim());
        foreach (string cand in AlgoliaCandidates(hintName))
            if (seen.Add(cand)) list.Add(cand);
        return list.Take(4).ToList();
    }

    // 收集所有近似命中作为候选，而不是按标题相似度只挑一个
    private static void QueryAlgoliaHits(string query, ConcurrentBag<LookupCandidate> bag, Action<string> say)
    {
        string url = AlgoliaUrl + "?query=" + Uri.EscapeDataString(query)
            + "&hitsPerPage=8&x-algolia-application-id=" + AlgoliaApp
            + "&x-algolia-api-key=" + AlgoliaKey;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ServerTimeoutSeconds));
            string json = Http.GetStringAsync(url, cts.Token).GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("hits", out var hits)) return;
            int added = 0;
            foreach (var h in hits.EnumerateArray())
            {
                string title = GetStr(h, "title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                double s = TitleScore(Norm(query), Norm(title));
                string ptype = GetStr(h, "productType");
                if (ptype != "Games" && !string.IsNullOrEmpty(ptype)) s -= 0.2;
                if (h.TryGetProperty("eshopDetails", out var ed) &&
                    GetStr(ed, "productType") == "ADD_ON_CONTENT") s -= 0.5;
                if (Regex.IsMatch(title, @"upgrade pack|expansion pass|bundle|dlc|demo",
                    RegexOptions.IgnoreCase)) s -= 0.4;
                if (s < 0.45) continue;
                string icon = SquareUrl(h);
                var urls = new List<string>();
                if (!string.IsNullOrEmpty(icon))
                {
                    urls.Add(icon);
                    string raw = Regex.Replace(icon, @"/c_fill,w_\d+,h_\d+/f_jpg/q_\d+/", "/q_auto/f_auto/");
                    if (raw != icon) urls.Add(raw);
                }
                bag.Add(new LookupCandidate
                {
                    Title = title, Publisher = GetStr(h, "softwarePublisher"),
                    NsuId = GetStr(h, "nsuid"), Source = L10n.T("任天堂商店索引"),
                    IconUrls = urls.ToArray(), Score = s, Query = query,
                });
                added++;
            }
            say?.Invoke(L10n.T("  商店索引「{0}」: {1} 条候选", (query), (added)));
        }
        catch (OperationCanceledException)
        {
            say?.Invoke(L10n.T("  商店索引「{0}」超过 {1} 秒未返回，已跳过", (query), (ServerTimeoutSeconds)));
        }
        catch (Exception ex) { say?.Invoke(L10n.T("  商店索引「{0}」不可用（{1}）", (query), (ex.GetType().Name))); }
    }

    private sealed class TitleDbInfo
    {
        public string Name, Publisher, Icon, NsuId;
        public string[] Languages = Array.Empty<string>();
    }

    private static void ReadTitleDb(string url, TitleDbInfo info, Action<string> say)
    {
        string json = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ServerTimeoutSeconds));
        try { json = Http.GetStringAsync(url, cts.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { say?.Invoke(L10n.T("  TitleDB 超过 {0} 秒未返回，已跳过", (ServerTimeoutSeconds))); return; }
        catch (Exception) { return; }
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (string.IsNullOrEmpty(info.Name)) info.Name = GetStr(r, "name");
            if (string.IsNullOrEmpty(info.Publisher)) info.Publisher = GetStr(r, "publisher");
            if (string.IsNullOrEmpty(info.NsuId)) info.NsuId = GetStr(r, "nsuid");
            string icon = GetStr(r, "icon");
            if (string.IsNullOrEmpty(info.Icon) && !string.IsNullOrEmpty(icon))
                info.Icon = icon.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + icon.Substring(7) : icon;
            if (info.Languages.Length == 0 && r.TryGetProperty("languages", out var langs) && langs.ValueKind == JsonValueKind.Array)
                info.Languages = langs.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrEmpty(x)).ToArray();
        }
        catch (Exception ex) { say?.Invoke(L10n.T("  TitleDB 解析失败（{0}）", (ex.GetType().Name))); }
    }

    // 并行下载一组图标候选，取第一个成功解码的；总超时 20s
    private static byte[] FetchIconsParallel(IEnumerable<(string Url, string Source)> candidates,
        Action<string> say, out string source)
    {
        source = null;
        var list = candidates.Where(x => !string.IsNullOrWhiteSpace(x.Url)).DistinctBy(x => x.Url).ToList();
        if (list.Count == 0) return null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ServerTimeoutSeconds));
        var tasks = list.Select(item => Task.Run<(byte[] Jpeg, string Source, long Quality, int Bytes)?>(async () =>
        {
            try
            {
                byte[] bytes = await Http.GetByteArrayAsync(item.Url, cts.Token).ConfigureAwait(false);
                if (bytes == null || bytes.Length < 64) return null;
                var res = IconProcessor.ProcessBytes(bytes);
                return (Jpeg: res.Jpeg, Source: item.Source, Quality: res.Quality, Bytes: res.Bytes);
            }
            catch { return null; }
        }, cts.Token)).ToArray();
        while (tasks.Length > 0)
        {
            var done = Task.WhenAny(tasks).GetAwaiter().GetResult();
            tasks = tasks.Where(t => t != done).ToArray();
            var r = done.GetAwaiter().GetResult();
            if (r?.Jpeg != null)
            {
                source = r.Value.Source;
                say?.Invoke(L10n.T("  已获取图标（{0}，256×256 Q{1}，{2} KB）", (source), (r.Value.Quality), L10n.Fmt((r.Value.Bytes / 1024.0), "F1")));
                cts.Cancel();
                return r.Value.Jpeg;
            }
        }
        return null;
    }

    // Same Cloudinary transform as SeedSwap's titleinfo_parse_store_icon()
    private static string SquareUrl(JsonElement hit)
    {
        string tf = $"c_fill,w_{SquareSize},h_{SquareSize}/f_jpg/q_92/";
        string sq = GetStr(hit, "productImageSquare");
        if (!string.IsNullOrEmpty(sq))
        {
            if (sq.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                sq = "https://" + sq.Substring(7);
            if (sq.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (sq.Contains("/q_auto/f_auto/")) return sq.Replace("/q_auto/f_auto/", "/" + tf);
                if (sq.Contains("/image/fetch/")) return sq.Replace("/image/fetch/", "/image/fetch/" + tf);
                return sq;
            }
            return "https://assets.nintendo.com/image/upload/" + tf + sq.TrimStart('/');
        }
        string pi = GetStr(hit, "productImage");
        if (!string.IsNullOrEmpty(pi))
            return "https://assets.nintendo.com/image/upload/" + tf + pi.TrimStart('/');
        return null;
    }

    private static void AddSource(OnlineMeta m, string s)
    {
        if (!m.Sources.Contains(s)) m.Sources.Add(s);
    }

    private static string GetStr(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static string Norm(string s) =>
        Regex.Replace(Regex.Replace((s ?? "").ToLowerInvariant().Replace("™", "").Replace("®", ""),
            @"[^\p{L}\p{N}\s]", " "), @"\s+", " ").Trim();

    private static double TitleScore(string q, string t)
    {
        if (q.Length == 0 || t.Length == 0) return 0;
        if (t.Contains(q)) return 1.0;
        var qw = q.Split(' ').Where(w => w.Length >= 2).ToArray();
        var tw = new HashSet<string>(t.Split(' ').Where(w => w.Length > 0));
        if (qw.Length == 0) return 0;
        int hit = qw.Count(w => tw.Contains(w));
        double s = 0.6 * hit / qw.Length;
        if (hit >= Math.Max(1, qw.Length / 2)) s += 0.2;
        return s;
    }
}
