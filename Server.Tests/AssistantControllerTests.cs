using System.Diagnostics;
using AmisAssistant.Server.Controllers;
using AmisAssistant.Server.Services.Assistant;
using Xunit;
using Xunit.Abstractions;

namespace AmisAssistant.Server.Tests;

public sealed class AssistantControllerTests(ITestOutputHelper output)
{
    /// <summary>Câu hỏi viết theo lối nói thật, không trùng nguyên văn mẫu trong help-topics.json.</summary>
    private static readonly (string Ask, string Topic)[] Real =
    [
        ("toi moi vao web lan dau thi phai lam gi", "bat-dau"), ("moi thang phai lam nhung viec gi tren web", "bat-dau"),
        ("sao toi khong thay cai menu ben trai dau ca", "hai-che-do"), ("lam sao chuyen qua lam cho cong ty khac", "doi-cong-ty"),
        ("muon gui sao ke voi bang luong cho ben ke toan thi bam vao dau", "gui-tai-lieu"), ("up file len cho nao", "gui-tai-lieu"),
        ("web no nhan file cua toi thanh thang 3 trong khi la thang 4", "sua-loai-file"), ("gui lai file moi thi file cu co bi de khong", "file-trung"),
        ("thang nay cong ty khong tra luong ma web cu nhac", "thang-khong-co"), ("dau cham than mau vang la sao", "y-nghia-bang-nam"),
        ("nut tai thang bi mo khong bam duoc", "tai-file-misa"), ("lay file de nhap vao misa o cho nao", "tai-file-misa"),
        ("web hoi khoan tien nay la gi thi toi chon the nao", "tra-loi-khoan-tien"), ("co 18 khoan tien phai tra loi tung cai mot a", "tra-loi-nhieu"),
        ("tich nhieu dong de tra loi cung luc", "tra-loi-nhieu"), ("goi y cua web co dung khong", "goi-y-khoan-tien"),
        ("chon xong chua thay cho luu", "luu-cau-tra-loi"), ("lo chon nham cau tra loi thi sua kieu gi", "luu-cau-tra-loi"),
        ("khach tra loi xong thi ke toan xem o dau", "ke-toan-xem-cau-tra-loi"), ("bam chay phan loai o dau", "chay-phan-loai"),
        ("web hach toan sai tai khoan thi sua the nao", "sua-dinh-khoan"), ("con 3 loi chan khong trinh duyet duoc", "loi-chan"),
        ("ai la nguoi duoc duyet thang", "duyet-ky"), ("lay bang ke thue gtgt quy 2", "bang-ke-vat"),
        ("tai zip ve roi thi dua vao misa kieu gi", "nhap-vao-misa"), ("nap danh sach khach hang tu misa len web", "danh-muc-nen"),
        ("muon web tu nho cach hach toan cho lan sau", "quy-tac-hach-toan"), ("cong trinh moi chua co ma thi them o dau", "ma-cong-trinh"),
        ("tai khoan 331 nghia la gi vay", "tai-khoan-hay-gap"), ("nhap sao ke vietcombank bang excel", "sao-ke"),
        ("so du cuoi ky bi lech", "lech-so-du"), ("gui bang cham cong o dau", "luong-bhxh"), ("doc hop dong scan pdf", "hop-dong"),
        ("xem cong trinh nao lai cong trinh nao lo", "cong-trinh-lai-lo"), ("mo xem file truc tiep tren web", "xem-truoc"),
        ("lay hoa don mua vao tu tong cuc thue", "dong-bo-hoa-don"), ("in hoa don ra pdf", "xuat-hoa-don"), ("toi co san file xml hoa don", "nhap-xml"),
        ("lay giay nop tien o dau", "dong-bo-to-khai"), ("cho web tu lay hoa don moi ngay", "lich-dong-bo"), ("sua loi 429 nhu nao", "loi-dong-bo"),
        ("kiem tra xem nha cung cap con hoat dong khong", "nha-cung-cap"), ("dang dong bo ma bam sang muc khac thi co bi ngat khong", "chuyen-tab"),
        ("ket noi google drive kieu gi", "kho-drive"), ("file toi gui nam o dau tren driver", "thu-muc-drive"), ("drive day dung luong roi", "dung-luong-drive"),
        ("mai toi dung may tinh khac thi co con du lieu khong", "may-khac"), ("cap quyen cho nhan vien moi", "phan-quyen"),
        ("nhan vien dang nhap xong bao cho duyet", "cho-duyet"), ("nhan vien nghi viec thi xoa tai khoan sao", "xoa-tai-khoan"),
        ("web loi thi bao cho ai", "phan-hoi"), ("man hinh trang tron khong hien gi", "tai-lai-web"), ("xem lai huong dan tung buoc", "xem-huong-dan"),
        ("tro ly co xem duoc so lieu cong ty toi khong", "an-toan"),
        // Gõ sai, gõ tắt, có dấu
        ("đồng bô hóa đơnn điện tử", "dong-bo-hoa-don"), ("xuat exel hoa don ban ra", "xuat-hoa-don"), ("đổi mst ntn", "doi-cong-ty"), ("chạy phân loaij nhiều tháng", "chay-phan-loai")
    ];

    /// <summary>Viết sau khi chốt cách chấm điểm. Lần đo đầu: 25/30 trả lời thẳng, 4 nằm trong lựa chọn, 1 chưa biết.</summary>
    private static readonly (string Ask, string Topic)[] Fresh =
    [
        ("em muốn đưa hồ sơ tháng 5 cho kế toán", "gui-tai-lieu"),
        ("công ty em tháng này không phát sinh lương", "thang-khong-co"),
        ("bấm vô đâu để tải file cho misa vậy", "tai-file-misa"),
        ("khoản này em không rõ là tiền gì thì chọn sao", "tra-loi-khoan-tien"),
        ("có cách nào trả lời một phát nhiều khoản không", "tra-loi-nhieu"),
        ("em bấm sai câu trả lời rồi", "luu-cau-tra-loi"),
        ("nợ có bị ngược thì chỉnh chỗ nào", "sua-dinh-khoan"),
        ("vì sao không trình duyệt được", "loi-chan"),
        ("sếp muốn trả lại cho nhân viên làm lại", "duyet-ky"),
        ("cần bảng kê vat đầu vào quý 1", "bang-ke-vat"),
        ("sao kê pdf của ngân hàng mb có đọc được không", "sao-ke"),
        ("số dư không khớp với ngân hàng", "lech-so-du"),
        ("em có 5 file pdf hợp đồng với nghiệm thu", "hop-dong"),
        ("thiếu mất mấy cái hóa đơn mua vào", "dong-bo-hoa-don"),
        ("xuất danh sách hóa đơn bán ra ra excel", "xuat-hoa-don"),
        ("lấy tờ khai thuế quý trước", "dong-bo-to-khai"),
        ("muốn web tự chạy đồng bộ lúc 12h trưa", "lich-dong-bo"),
        ("nó báo token hết hạn", "loi-dong-bo"),
        ("đang tải file mà lỡ bấm sang chỗ khác", "chuyen-tab"),
        ("ổ drive bị đầy", "dung-luong-drive"),
        ("thêm một bạn nhân viên vào làm chung", "phan-quyen"),
        ("em đăng nhập rồi mà nó kêu chờ duyệt", "cho-duyet"),
        ("web chạy chậm quá", "tai-lai-web"),
        ("muốn chụp màn hình gửi cho kỹ thuật", "phan-hoi"),
        ("ở nhà em dùng laptop khác có thấy dữ liệu không", "may-khac"),
        ("632 với 154 khác gì nhau", "tai-khoan-hay-gap"),
        ("làm sao biết nhà cung cấp đã ngừng hoạt động", "nha-cung-cap"),
        ("thêm quy tắc để lần sau tự hạch toán", "quy-tac-hach-toan"),
        ("đổi công ty đang xem", "doi-cong-ty"),
        ("chỗ nào xem lãi lỗ từng công trình", "cong-trinh-lai-lo"),
    ];

    private static string Title(string id) => HelpSearch.Default.Find(id)!.Question;

    [Fact]
    public void UnderstandsHowPeopleReallyAsk() => Check(Real, 0.85);

    [Fact]
    public void UnderstandsQuestionsItWasNotTunedOn() => Check(Fresh, 0.7);

    private void Check((string Ask, string Topic)[] questions, double needed)
    {
        int direct = 0, offered = 0;
        var wrong = new List<string>();
        foreach (var (ask, topic) in questions)
        {
            var hits = HelpSearch.Default.Search(ask);
            var res = AssistantController.Answer(ask);
            if (res.Answer == HelpSearch.Default.Find(topic)!.Answer) direct++;
            else if (res.Suggestions.Contains(Title(topic))) offered++;
            else wrong.Add($"{ask} → muốn {topic}, ra {res.Mode} {string.Join(", ", hits.Take(3).Select(h => $"{h.Topic.Id} {h.Score:0.00}"))}");
            if (res.Answer != HelpSearch.Default.Find(topic)!.Answer) output.WriteLine($"{res.Mode,-7}{ask} [{topic}] {string.Join(", ", hits.Take(3).Select(h => $"{h.Topic.Id} {h.Score:0.00}"))}");
        }
        output.WriteLine($"{questions.Length} câu: trả lời thẳng {direct}, đưa ra trong lựa chọn {offered}, lạc {wrong.Count}");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.True(direct >= questions.Length * needed, $"Chỉ trả lời thẳng {direct}/{questions.Length}");
    }

    [Theory]
    [InlineData("hôm nay thời tiết hà nội thế nào")]
    [InlineData("giá vàng hôm nay bao nhiêu")]
    [InlineData("viết cho tôi bài thơ về mùa thu")]
    [InlineData("đội tuyển việt nam đá mấy giờ")]
    [InlineData("asdkjh qwe zxc")]
    [InlineData("nấu phở bò ra sao")]
    public void DoesNotInventAnswersOutsideTheGuide(string question)
    {
        var res = AssistantController.Answer(question);
        output.WriteLine($"{res.Mode} {string.Join(", ", HelpSearch.Default.Search(question).Take(2).Select(h => $"{h.Topic.Id} {h.Score:0.00}"))}");
        Assert.Equal("none", res.Mode);
        Assert.Equal("FEEDBACK", res.Section);
    }

    [Theory]
    [InlineData("alo")]
    [InlineData("Chào bạn")]
    [InlineData("hi")]
    [InlineData("có ai không")]
    [InlineData("cảm ơn nhé")]
    public void SmallTalkIsNotTreatedAsAQuestion(string question) => Assert.Equal("chat", AssistantController.Answer(question).Mode);

    [Fact]
    public void AVagueQuestionGetsChoicesInsteadOfAGuess()
    {
        var res = AssistantController.Answer("hóa đơn");
        Assert.True(res.Mode == "choose" || res.Suggestions.Count >= 3);
        Assert.All(res.Suggestions, s => Assert.Contains(HelpSearch.Default.Topics, t => t.Question == s));
    }

    [Fact]
    public void UsesTheOpenScreenAndThePreviousQuestion()
    {
        Assert.Equal(HelpSearch.Default.Find("hop-dong")!.Answer, AssistantController.Answer("màn này dùng để làm gì", "STEP4").Answer);
        Assert.Equal(HelpSearch.Default.Find("loi-dong-bo")!.Answer, AssistantController.Answer("chi tiết hơn", history: [new("user", "lỗi 429 là gì"), new("assistant", "…")]).Answer);
    }

    [Fact]
    public void EveryTopicIsReachableAndWellFormed()
    {
        var help = HelpSearch.Default;
        string[] sections = ["", "HOME", "INVOICES", "TAX", "BANK", "STEP3", "STEP4", "STEP5", "MASTER_A", "SCHEDULES", "DRIVE", "IAM", "FEEDBACK", "TOUR"];
        Assert.Equal(help.Topics.Count, help.Topics.Select(t => t.Id).Distinct().Count());
        foreach (var t in help.Topics)
        {
            Assert.Contains(t.Section, sections);
            Assert.All(t.Next, id => Assert.NotNull(help.Find(id)));
            // Bấm vào câu hỏi gợi ý phải ra đúng câu trả lời của nó.
            Assert.Equal(t.Answer, AssistantController.Answer(t.Question).Answer);
        }
    }

    [Fact]
    public void SearchIsLightEnoughForTheServer()
    {
        AssistantController.Answer("khởi động");
        // Chỉ đo luồng này vì các bài thử khác chạy cùng lúc. Thời gian chỉ in ra để xem: máy đóng gói bận hay rảnh không được chặn phát hành.
        var before = GC.GetAllocatedBytesForCurrentThread();
        var copy = new HelpSearch(HelpSearch.Default.Topics);
        var used = (GC.GetAllocatedBytesForCurrentThread() - before) / 1024;
        var times = Real.Select(q =>
        {
            var clock = Stopwatch.StartNew();
            copy.Search(q.Ask);
            return clock.Elapsed.TotalMilliseconds;
        }).Order().ToList();
        var typical = times[times.Count / 2];
        output.WriteLine($"Bộ nhớ {used} KB, mỗi câu {typical:0.00} ms");
        Assert.InRange(used, 1, 16 * 1024);
    }

    [Fact]
    public void MasksPersonalDetailsBeforeAskingOnline() =>
        Assert.Equal("MST [số] chuyển [số] cho [email] tháng 5/2026", AssistantController.Mask("MST 0111192875 chuyển 20.000.000 cho a.b@gmail.com tháng 5/2026"));
}
