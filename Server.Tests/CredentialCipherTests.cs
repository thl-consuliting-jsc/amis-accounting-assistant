using FdiEInvoice.Core.Models;
using FdiEInvoice.Core.Services;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Server.Tests;

/// <summary>Mật khẩu cổng thuế không được nằm dạng chữ thường trong kho, nhưng web vẫn phải đọc lại được để tự đăng nhập.</summary>
public sealed class CredentialCipherTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("thl-cipher-").FullName;
    private string Db => Path.Combine(_dir, "etax.json");
    public void Dispose() => Directory.Delete(_dir, true);

    private CredentialCipher Cipher(string keys = "keys") =>
        new(DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(_dir, keys)), b => b.SetApplicationName("test")));

    private static CompanyAccountEntity Account(string tax, string? gdt, string? tdt) =>
        new() { TaxCode = tax, CompanyName = "Công ty mẫu", GdtUsername = tax, GdtPassword = gdt, TdtPassword = tdt };

    [Fact]
    public async Task NewPasswordsAreStoredEncryptedAndStillReadable()
    {
        var repo = new LocalJsonFdiRepository(Db, Cipher());
        var input = Account("0100000001", "Mật-khẩu#1", "ThueDT@2");
        var saved = await repo.UpsertCompanyAsync(input);
        await repo.SaveCompanyTokenAsync("0100000001", "token-bi-mat");

        Assert.Equal("Mật-khẩu#1", saved.GdtPassword);
        Assert.Equal("Mật-khẩu#1", input.GdtPassword);
        var file = await File.ReadAllTextAsync(Db);
        foreach (var secret in new[] { "khẩu#1", "ThueDT@2", "token-bi-mat" }) Assert.DoesNotContain(secret, System.Text.RegularExpressions.Regex.Unescape(file));

        // Khởi động lại vẫn đọc được; sửa tên công ty không làm mất mật khẩu.
        var again = new LocalJsonFdiRepository(Db, Cipher());
        await again.UpsertCompanyAsync(new CompanyAccountEntity { TaxCode = "0100000001", CompanyName = "Tên mới" });
        var c = Assert.Single(await again.GetCompaniesAsync());
        Assert.Equal(("Tên mới", "Mật-khẩu#1", "ThueDT@2", "token-bi-mat"), (c.CompanyName, c.GdtPassword, c.TdtPassword, c.SavedToken));
    }

    [Fact]
    public async Task OldPlainPasswordsKeepWorkingAndAreEncryptedOnce()
    {
        await new LocalJsonFdiRepository(Db).UpsertCompanyAsync(Account("0100000002", "cu-chu-thuong", null));
        var repo = new LocalJsonFdiRepository(Db, Cipher());
        Assert.Equal("cu-chu-thuong", Assert.Single(await repo.GetCompaniesAsync()).GdtPassword);

        Assert.Equal(1, await repo.EncryptStoredCredentialsAsync());
        Assert.Equal(0, await repo.EncryptStoredCredentialsAsync());

        Assert.DoesNotContain("cu-chu-thuong", await File.ReadAllTextAsync(Db));
        Assert.Equal("cu-chu-thuong", Assert.Single(await repo.GetCompaniesAsync()).GdtPassword);
    }

    [Fact]
    public async Task AWrongKeyNeverLeaksOrDestroysTheStoredValue()
    {
        await new LocalJsonFdiRepository(Db, Cipher()).UpsertCompanyAsync(Account("0100000003", "bi-mat", null));

        var wrong = new LocalJsonFdiRepository(Db, Cipher("khoa-khac"));
        Assert.Null(Assert.Single(await wrong.GetCompaniesAsync()).GdtPassword);
        await wrong.UpsertCompanyAsync(new CompanyAccountEntity { TaxCode = "0100000003", CompanyName = "Đổi tên" });

        Assert.Equal("bi-mat", Assert.Single(await new LocalJsonFdiRepository(Db, Cipher()).GetCompaniesAsync()).GdtPassword);
    }
}
