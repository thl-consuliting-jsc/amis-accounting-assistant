using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AmisAssistant.Server.Services.Assistant;

public sealed record HelpTopic(string Id, string Group, string Question, string[] Ask, string Answer, string Section, string[] Next);

public sealed record HelpHit(HelpTopic Topic, double Score);

/// <summary>
/// Tìm hướng dẫn sát câu hỏi nhất, chạy ngay trong bộ nhớ, không cần mô hình AI hay cơ sở dữ liệu.
/// Mỗi chủ đề có nhiều cách hỏi mẫu trong help-topics.json. Câu hỏi được so với từng mẫu theo từ và cặp từ,
/// từ càng hiếm càng nặng điểm; từ lạ kéo điểm xuống nên câu ngoài phạm vi không bị trả lời bừa.
/// </summary>
public sealed class HelpSearch
{
    /// <summary>Từ mức này thì trả lời thẳng, thấp hơn thì hỏi lại, dưới Unsure thì nhận là chưa biết.</summary>
    public const double Sure = 0.54, Unsure = 0.3;

    /// <summary>Điểm vừa phải nhưng bỏ xa chủ đề thứ hai thì cũng đủ chắc.</summary>
    public const double Fair = 0.4, Lead = 0.12;

    private const double BigramWeight = 0.7, AnswerWeight = 0.6, TypoWeight = 0.85;

    private static readonly (string Alias, string Text)[] Synonyms =
    [
        ("hddt", "hoa don dien tu"), ("hdkt", "hop dong"), ("bbnt", "bien ban nghiem thu"), ("dntt", "de nghi thanh toan"),
        ("gdt", "cong thue"), ("gnt", "giay nop tien"), ("ncc", "nha cung cap"), ("kh", "khach hang"), ("dvc", "dich vu cong"),
        ("tdt", "thue dien tu"), ("ktt", "ke toan truong"), ("nv", "nhan vien"), ("dn", "cong ty"), ("doanh nghiep", "cong ty"),
        ("cty", "cong ty"), ("ma so thue", "mst"), ("driver", "drive"), ("up", "gui"), ("upload", "gui"), ("up load", "gui"),
        ("day len", "gui"), ("download", "tai"), ("dowload", "tai"), ("export", "xuat"), ("import", "nhap"), ("sync", "dong bo"),
        ("amis", "misa"), ("background", "chay nen"), ("hach toan", "dinh khoan"), ("tep", "file"), ("tk", "tai khoan"),
        ("tai lieu", "tai lieu file"), ("gtgt", "vat"), ("hoa don do", "hoa don"), ("bao cao", "bang ke"), ("tat may", "dong web"),
        ("phe duyet", "duyet"), ("delete", "xoa"), ("sep", "ke toan truong"), ("fix", "sua"), ("chinh sua", "sua"), ("bi mat", "mat")
    ];

    private static readonly HashSet<string> Common = new(
        ("cach the nao lam sao nhu la gi o dau cho toi minh duoc khong thi co web bi muon de nay kia voi va hay ban a ad oi giup can xin " +
         "hoi ko k em anh chi t tao may m u thay roi chua dc dk vay nhi nhe ha nua cai nhung moi mot luc khi se da dang phai tren trong vao ra len ai no lan dau xong nguoi viec kieu theo").Split(' '), StringComparer.Ordinal);

    private sealed record Sample(HelpTopic Topic, HashSet<string> Terms, double Total);

    private readonly List<Sample> _samples = [];
    private readonly Dictionary<string, HashSet<string>> _asked = [], _answered = [];
    private readonly Dictionary<string, double> _weight = new(StringComparer.Ordinal);
    private readonly HashSet<string> _words = new(StringComparer.Ordinal);
    private readonly double _unknown;

    public static HelpSearch Default { get; } = Load();

    public IReadOnlyList<HelpTopic> Topics { get; }

    public HelpSearch(IReadOnlyList<HelpTopic> topics)
    {
        Topics = topics;
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var topic in topics)
        {
            var asked = topic.Ask.Append(topic.Question).Select(s => Terms(Words(s))).ToList();
            _asked[topic.Id] = asked.SelectMany(s => s).ToHashSet(StringComparer.Ordinal);
            _answered[topic.Id] = Terms(Words(topic.Answer));
            foreach (var term in _asked[topic.Id].Union(_answered[topic.Id]))
                used[term] = used.GetValueOrDefault(term) + 1;
        }
        foreach (var (term, count) in used)
        {
            _weight[term] = Weigh(term, Math.Log(1 + (topics.Count - count + 0.5) / (count + 0.5)));
            if (!term.Contains(' ')) _words.Add(term);
        }
        _unknown = Math.Log(1 + topics.Count / 2.5);
        foreach (var topic in topics)
            foreach (var terms in topic.Ask.Append(topic.Question).Select(s => Terms(Words(s))))
                _samples.Add(new(topic, terms, terms.Sum(t => _weight[t])));
    }

    public static bool IsSure(IReadOnlyList<HelpHit> hits) =>
        hits.Count > 0 && (hits[0].Score >= Sure || (hits[0].Score >= Fair && (hits.Count == 1 || hits[0].Score - hits[1].Score >= Lead)));

    public HelpTopic? Find(string? id) => Topics.FirstOrDefault(t => t.Id == id);

    public List<HelpHit> Search(string question)
    {
        var words = Words(question);
        var asked = new Dictionary<string, double>(StringComparer.Ordinal);
        var fixedWords = new List<string>();
        foreach (var word in words)
        {
            var known = _words.Contains(word) || Common.Contains(word) ? word : Nearest(word);
            fixedWords.Add(known ?? word);
            asked[known ?? word] = known == null || known == word ? 1 : TypoWeight;
        }
        var query = Terms(fixedWords);
        // Cặp từ lạ không tính là thiếu, vì mỗi người nói một kiểu.
        double WeightOf(string t) => _weight.TryGetValue(t, out var w) ? w : t.Contains(' ') ? 0 : Weigh(t, _unknown);
        var total = query.Sum(WeightOf);
        if (total <= 0) return [];
        // Câu gần như toàn từ đệm ("phải làm gì") thì không đủ căn cứ để chắc chắn.
        var evidence = Math.Min(1, query.Where(t => !t.Contains(' ') && !Common.Contains(t)).Sum(WeightOf) / _unknown);
        var exact = Normalize(question);
        double Matched(HashSet<string> terms) => query.Where(terms.Contains).Sum(t => WeightOf(t) * asked.GetValueOrDefault(t, 1));

        return _samples.GroupBy(s => s.Topic).Select(group =>
        {
            var best = group.Max(s =>
            {
                var hit = Matched(s.Terms);
                return 0.7 * hit / total + 0.3 * hit / s.Total;
            });
            var (inAsk, inAnswer) = (_asked[group.Key.Id], _answered[group.Key.Id]);
            var spread = query.Sum(t => WeightOf(t) * asked.GetValueOrDefault(t, 1) * (inAsk.Contains(t) ? 1 : inAnswer.Contains(t) ? AnswerWeight : 0)) / total;
            return new HelpHit(group.Key, exact == Normalize(group.Key.Question) ? 1 : evidence * (0.55 * best + 0.45 * spread));
        }).Where(h => h.Score > 0).OrderByDescending(h => h.Score).ToList();
    }

    /// <summary>Bỏ dấu, chữ thường, chỉ giữ chữ và số.</summary>
    public static string Normalize(string? input)
    {
        var sb = new StringBuilder();
        foreach (var ch in (input ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) sb.Append(ch == 'đ' ? 'd' : ch);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    private static List<string> Words(string text)
    {
        var padded = $" {Normalize(text)} ";
        foreach (var (alias, full) in Synonyms) padded = padded.Replace($" {alias} ", $" {full} ", StringComparison.Ordinal);
        return padded.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static HashSet<string> Terms(List<string> words)
    {
        var terms = new HashSet<string>(words, StringComparer.Ordinal);
        for (var i = 1; i < words.Count; i++)
            if (!Common.Contains(words[i - 1]) || !Common.Contains(words[i])) terms.Add($"{words[i - 1]} {words[i]}");
        return terms;
    }

    private static double Weigh(string term, double rarity)
    {
        var parts = term.Split(' ');
        var factor = parts.Length == 2 ? BigramWeight : 1;
        return rarity * factor * (parts.Any(Common.Contains) ? parts.Length == 2 ? 0.4 : 0.12 : 1);
    }

    /// <summary>Từ gõ sai một chữ thì lấy từ đúng gần nhất, chỉ khi không có hai từ cùng gần.</summary>
    private string? Nearest(string word)
    {
        if (word.Length < 4 || word.Any(char.IsDigit)) return null;
        var close = _words.Where(w => w.Length >= 3 && OneEditApart(word, w)).Take(2).ToList();
        return close.Count == 1 ? close[0] : null;
    }

    private static bool OneEditApart(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        if (a.Length == b.Length)
            return a[(i + 1)..] == b[(i + 1)..] || (i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..]);
        return a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }

    private static HelpSearch Load()
    {
        using var stream = typeof(HelpSearch).Assembly.GetManifestResourceStream("help-topics.json")
            ?? throw new InvalidOperationException("Thiếu help-topics.json trong bản dựng.");
        return new(JsonSerializer.Deserialize<List<HelpTopic>>(stream, JsonSerializerOptions.Web)!);
    }
}
