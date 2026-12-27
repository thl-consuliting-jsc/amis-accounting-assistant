using System.Text.RegularExpressions;
using AmisAssistant.Server.Modules.CFlow.Contracts;
using AmisAssistant.Server.Modules.Identity.Infrastructure;

namespace AmisAssistant.Server.Modules.CFlow.Application;

public static partial class WaitingDocuments
{
    public static List<StoredFileRef> Find(IEnumerable<StoredFileRef> files, IReadOnlyList<ContractRowDto> contracts, IReadOnlyList<ContractMilestoneRowDto> milestones)
    {
        var ids = contracts.Select(c => c.DriveFileId).Concat(milestones.Select(m => m.DriveFileId)).Where(id => !string.IsNullOrEmpty(id)).ToHashSet();
        var hashes = contracts.Select(c => c.FileSha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Mã nghiệm thu, đề nghị thanh toán kết thúc bằng 10 ký tự đầu của mã băm file.
        bool IsMilestone(string sha) => sha.Length >= 10 && milestones.Any(m => m.Id.EndsWith(":" + sha[..10], StringComparison.OrdinalIgnoreCase));
        return files.Where(f => ReadableRegex().IsMatch(f.FileName) && !ids.Contains(f.DriveFileId) &&
            !(f.Sha256.Length > 0 && hashes.Contains(f.Sha256)) && !IsMilestone(f.Sha256)).ToList();
    }

    // Báo giá, phụ lục và hồ sơ khác không có bước duyệt nên không nhắc.
    [GeneratedRegex(@"_(HDKT|BBNT|DNTT|QT)_.*\.(pdf|png|jpe?g|webp)$", RegexOptions.IgnoreCase)]
    private static partial Regex ReadableRegex();
}
