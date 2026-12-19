using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace UNAFinal.Core.Common;

public static class DatabaseExceptionHelper
{
    public static bool IsUniqueViolation(DbUpdateException ex)
    {
        Exception? cur = ex;
        while (cur is not null)
        {
            if (cur is SqlException sqlEx && sqlEx.Number is 2601 or 2627)
                return true;
            if (cur is SqliteException sqliteEx && sqliteEx.SqliteErrorCode == 19)
                return true;
            cur = cur.InnerException;
        }
        return false;
    }
}

public enum ErrorCode { None, Validation, Forbidden, NotFound, InvalidState, Conflict }

public sealed record PotentialDuplicateClient(
    string ClientId,
    string DisplayId,
    string DisplayName,
    string Pcn,
    DateTime? DateOfBirth,
    int Age,
    string Sector);

public class ServiceResult
{
    public bool Success => Code == ErrorCode.None;
    public ErrorCode Code { get; init; }
    public List<string> Errors { get; init; } = new();
    public bool RequiresDuplicateConfirmation { get; init; }
    public List<PotentialDuplicateClient> DuplicateMatches { get; init; } = new();
    public string Message => string.Join(" ", Errors);

    public static ServiceResult Ok() => new();
    public static ServiceResult Fail(ErrorCode code, params string[] errors) =>
        new() { Code = code, Errors = errors.ToList() };
    public static ServiceResult Fail(ErrorCode code, IEnumerable<string> errors) =>
        new() { Code = code, Errors = errors.ToList() };
    public static ServiceResult PotentialDuplicate(string message, List<PotentialDuplicateClient> matches) =>
        new()
        {
            Code = ErrorCode.Conflict,
            Errors = new List<string> { message },
            RequiresDuplicateConfirmation = true,
            DuplicateMatches = matches
        };
}

public sealed class ServiceResult<T> : ServiceResult
{
    public T? Value { get; init; }

    public static ServiceResult<T> Ok(T value) => new() { Value = value };
    public new static ServiceResult<T> Fail(ErrorCode code, params string[] errors) =>
        new() { Code = code, Errors = errors.ToList() };
    public new static ServiceResult<T> Fail(ErrorCode code, IEnumerable<string> errors) =>
        new() { Code = code, Errors = errors.ToList() };
    public new static ServiceResult<T> PotentialDuplicate(string message, List<PotentialDuplicateClient> matches) =>
        new()
        {
            Code = ErrorCode.Conflict,
            Errors = new List<string> { message },
            RequiresDuplicateConfirmation = true,
            DuplicateMatches = matches
        };
    public static ServiceResult<T> From(ServiceResult r) => new()
    {
        Code = r.Code,
        Errors = r.Errors,
        RequiresDuplicateConfirmation = r.RequiresDuplicateConfirmation,
        DuplicateMatches = r.DuplicateMatches
    };
}

public interface IClock
{
    DateTime UtcNow { get; }
    DateTime Today { get; }
}

public static class PhTime
{
    public static readonly TimeZoneInfo ManilaZone = ResolveManilaZone();

    private static TimeZoneInfo ResolveManilaZone()
    {
        foreach (var id in new[] { "Asia/Manila", "Singapore Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("PHT", TimeSpan.FromHours(8), "Philippine Standard Time", "Philippine Standard Time");
    }

    public static DateTime FromUtc(DateTime utc)
    {
        var normalized = utc.Kind switch
        {
            DateTimeKind.Utc => utc,
            DateTimeKind.Local => utc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(utc, DateTimeKind.Utc)
        };
        return TimeZoneInfo.ConvertTimeFromUtc(normalized, ManilaZone);
    }

    public static DateTime Today(DateTime utcNow) => FromUtc(utcNow).Date;

    public static DateTime ToUtc(DateTime phLocal)
    {
        var unspecified = DateTime.SpecifyKind(phLocal, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, ManilaZone);
    }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
    public DateTime Today => PhTime.Today(DateTime.UtcNow);
}

/// <summary>Pagination helper shared by every list in the application.</summary>
public sealed record PageInfo(int Page, int PageSize, int TotalRecords)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalRecords / (double)PageSize));
    public int From => TotalRecords == 0 ? 0 : (Page - 1) * PageSize + 1;
    public int To => TotalRecords == 0 ? 0 : Math.Min(Page * PageSize, TotalRecords);
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;
    /// <summary>Text such as "11–20 of 45" or "0–0 of 0".</summary>
    public string RangeText => $"{From}–{To} of {TotalRecords}";

    public static int Clamp(int page, int pageSize, int total)
    {
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        return Math.Min(Math.Max(1, page), pages);
    }
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, PageInfo Info);

public static class Paging
{
    public const int DefaultPageSize = 10;
    public const int ManagementPageSize = 12;

    public static PagedResult<T> Page<T>(IEnumerable<T> source, int page, int pageSize = DefaultPageSize)
    {
        var list = source as IReadOnlyList<T> ?? source.ToList();
        var clamped = PageInfo.Clamp(page, pageSize, list.Count);
        var items = list.Skip((clamped - 1) * pageSize).Take(pageSize).ToList();
        return new PagedResult<T>(items, new PageInfo(clamped, pageSize, list.Count));
    }

    public static async Task<PagedResult<T>> PageAsync<T>(IQueryable<T> query, int page, int pageSize = DefaultPageSize,
        CancellationToken ct = default)
    {
        var total = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(query, ct);
        var clamped = PageInfo.Clamp(page, pageSize, total);
        var items = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            query.Skip((clamped - 1) * pageSize).Take(pageSize), ct);
        return new PagedResult<T>(items, new PageInfo(clamped, pageSize, total));
    }
}

public static class NameMasker
{
    private const char Bullet = '•';

    /// <summary>"Soledad Martinez" becomes "S•••••• M•••••••". Every name token is masked.</summary>
    public static string Mask(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return "";
        var tokens = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', tokens.Select(t => t.Length <= 1 ? t : t[0] + new string(Bullet, t.Length - 1)));
    }
}

public enum PasswordVerifyResult
{
    Failed,
    Verified,
    VerifiedNeedsRehash,
    UnsupportedFormat
}

public interface IPasswordHasher
{
    int WorkFactor { get; }
    string Hash(string password);
    bool Verify(string password, string storedHash);
    PasswordVerifyResult VerifyDetailed(string password, string storedHash);
}

public sealed class BcryptPasswordHasher : IPasswordHasher
{
    public int WorkFactor => PasswordHasher.DefaultWorkFactor;
    public string Hash(string password) => PasswordHasher.Hash(password);
    public bool Verify(string password, string storedHash) => PasswordHasher.Verify(password, storedHash);
    public PasswordVerifyResult VerifyDetailed(string password, string storedHash) => PasswordHasher.VerifyDetailed(password, storedHash);
}

public static class PasswordHasher
{
    public const int DefaultWorkFactor = 12;
    public const int MaxUtf8Bytes = 72;
    private const int LegacyIterations = 100_000;
    private static readonly Regex BcryptRx = new(@"^\$2[aby]\$(\d{2})\$[./A-Za-z0-9]{53}$", RegexOptions.Compiled);

    public static bool IsBcryptHash(string? value) =>
        !string.IsNullOrWhiteSpace(value) && BcryptRx.IsMatch(value);

    public static bool IsLegacyPbkdf2Hash(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) || iterations < 10_000)
            return false;
        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var hash = Convert.FromBase64String(parts[2]);
            return salt.Length >= 16 && hash.Length >= 16;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static bool IsSupportedHashFormat(string? value) =>
        IsBcryptHash(value) || IsLegacyPbkdf2Hash(value);

    public static bool ExceedsMaxBytes(string? password) =>
        !string.IsNullOrEmpty(password) && Encoding.UTF8.GetByteCount(password) > MaxUtf8Bytes;

    public static string Hash(string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password cannot be empty.", nameof(password));
        if (IsSupportedHashFormat(password))
            throw new InvalidOperationException("Refusing to double-hash an existing password hash.");
        if (ExceedsMaxBytes(password))
            throw new ArgumentException($"Password exceeds BCrypt maximum of {MaxUtf8Bytes} UTF-8 bytes.", nameof(password));

        return BCrypt.Net.BCrypt.HashPassword(password, DefaultWorkFactor);
    }

    public static bool Verify(string password, string stored) =>
        VerifyDetailed(password, stored) is PasswordVerifyResult.Verified or PasswordVerifyResult.VerifiedNeedsRehash;

    public static PasswordVerifyResult VerifyDetailed(string password, string stored)
    {
        if (string.IsNullOrEmpty(stored))
            return PasswordVerifyResult.UnsupportedFormat;

        var bcryptMatch = BcryptRx.Match(stored);
        if (bcryptMatch.Success)
        {
            if (string.IsNullOrEmpty(password) || ExceedsMaxBytes(password))
                return PasswordVerifyResult.Failed;

            if (!BCrypt.Net.BCrypt.Verify(password, stored))
                return PasswordVerifyResult.Failed;

            var cost = int.Parse(bcryptMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            return cost == DefaultWorkFactor
                ? PasswordVerifyResult.Verified
                : PasswordVerifyResult.VerifiedNeedsRehash;
        }

        if (IsLegacyPbkdf2Hash(stored))
        {
            if (string.IsNullOrEmpty(password))
                return PasswordVerifyResult.Failed;

            var parts = stored.Split('.');
            var iterations = int.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture);
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected)
                ? PasswordVerifyResult.VerifiedNeedsRehash
                : PasswordVerifyResult.Failed;
        }

        return PasswordVerifyResult.UnsupportedFormat;
    }

    /// <summary>Produces a legacy PBKDF2-SHA256 hash solely to validate safe post-login upgrade paths in tests.</summary>
    public static string CreateLegacyPbkdf2HashForUpgradeTesting(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, LegacyIterations, HashAlgorithmName.SHA256, 32);
        return $"{LegacyIterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }
}

public static class AccountCredentialRules
{
    private const string UpperChars = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string LowerChars = "abcdefghijkmnopqrstuvwxyz";
    private const string DigitChars = "23456789";
    private const string SymbolChars = "!@#$%&*?";
    private const string AllChars = UpperChars + LowerChars + DigitChars + SymbolChars;
    private static readonly Regex UsernameRx = new(@"^[a-z0-9](?:[a-z0-9._-]{1,48}[a-z0-9])$", RegexOptions.Compiled);

    /// <summary>Cryptographically random temporary password (12 chars) meeting all complexity checks.</summary>
    public static string GenerateTemporaryPassword(int length = 12)
    {
        var size = Math.Max(12, length);
        var chars = new char[size];
        chars[0] = UpperChars[RandomNumberGenerator.GetInt32(UpperChars.Length)];
        chars[1] = UpperChars[RandomNumberGenerator.GetInt32(UpperChars.Length)];
        chars[2] = LowerChars[RandomNumberGenerator.GetInt32(LowerChars.Length)];
        chars[3] = LowerChars[RandomNumberGenerator.GetInt32(LowerChars.Length)];
        chars[4] = DigitChars[RandomNumberGenerator.GetInt32(DigitChars.Length)];
        chars[5] = DigitChars[RandomNumberGenerator.GetInt32(DigitChars.Length)];
        chars[6] = SymbolChars[RandomNumberGenerator.GetInt32(SymbolChars.Length)];
        chars[7] = SymbolChars[RandomNumberGenerator.GetInt32(SymbolChars.Length)];
        for (var i = 8; i < size; i++)
            chars[i] = AllChars[RandomNumberGenerator.GetInt32(AllChars.Length)];

        for (var i = size - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars);
    }

    public static string NormalizeUsername(string? username) => (username ?? "").Trim().ToLowerInvariant();
    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static bool IsValidUsername(string? username) =>
        UsernameRx.IsMatch(NormalizeUsername(username));

    public static bool IsValidEmail(string? email)
    {
        var clean = NormalizeEmail(email);
        if (clean.Length is < 5 or > 200 || clean.Contains(' ')) return false;
        var at = clean.IndexOf('@');
        if (at <= 0 || at != clean.LastIndexOf('@')) return false;
        var domain = clean[(at + 1)..];
        if (!domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.')) return false;
        return System.Net.Mail.MailAddress.TryCreate(clean, out _);
    }

    public static List<string> ValidateNewPassword(string? password)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password))
        {
            errors.Add("New password is required.");
            return errors;
        }
        if (password.Length < 8)
            errors.Add("New password must be at least 8 characters long.");
        if (PasswordHasher.ExceedsMaxBytes(password))
            errors.Add($"New password must be {PasswordHasher.MaxUtf8Bytes} UTF-8 bytes or fewer.");
        if (!password.Any(char.IsUpper))
            errors.Add("New password must contain at least one uppercase letter.");
        if (!password.Any(char.IsLower))
            errors.Add("New password must contain at least one lowercase letter.");
        if (!password.Any(char.IsDigit))
            errors.Add("New password must contain at least one number.");
        if (!password.Any(ch => !char.IsLetterOrDigit(ch)))
            errors.Add("New password must contain at least one special character (e.g., !@#$%&*).");
        return errors;
    }

    public static string ComposeFullName(string? first, string? middle, string? last, string? suffix)
    {
        var baseName = Text.Join(first, middle, last);
        var suf = Text.NormalizeSpaces(suffix);
        return string.IsNullOrWhiteSpace(suf) ? baseName : $"{baseName} {suf}";
    }

    public static (string First, string Middle, string Last, string Suffix) ParseLegacyFullName(string? fullName)
    {
        var tokens = Text.NormalizeSpaces(fullName).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return ("", "", "", "");
        if (tokens.Length == 1) return (tokens[0], "", "", "");
        if (tokens.Length == 2) return (tokens[0], "", tokens[1], "");
        return (string.Join(' ', tokens[..^1]), "", tokens[^1], "");
    }
}

public static class Text
{
    public static string Clean(string? s) => (s ?? "").Trim();

    public static string NormalizeSpaces(string? s) =>
        string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));

    public static string Join(params string?[] parts) =>
        string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => NormalizeSpaces(p)));
}

public static class PhoneRules
{
    private static readonly Regex MobileRx = new(@"^(09|\+639)\d{9}$", RegexOptions.Compiled);
    public const string InvalidMessage = "Enter a valid Philippine mobile number starting with 09 or +639 (e.g., 09171234567 or +639171234567).";

    public static string Normalize(string? s) =>
        (s ?? "").Trim().Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "");

    public static bool IsValid(string? s) => MobileRx.IsMatch(Normalize(s));
}

public static class PcnRules
{
    public static string Clean(string? s) => Text.NormalizeSpaces(s);

    /// <summary>
    /// Canonical comparison key ignoring whitespace and hyphens while preserving leading zeroes.
    /// Does not enforce unconfirmed PCN formatting rules.
    /// </summary>
    public static string NormalizeKey(string? s)
    {
        var cleaned = Clean(s);
        if (cleaned.Length == 0) return "";
        return new string(cleaned.Where(ch => !char.IsWhiteSpace(ch) && ch != '-').ToArray()).ToLowerInvariant();
    }

    public static bool Matches(string? a, string? b)
    {
        var key = NormalizeKey(a);
        return key.Length > 0 && string.Equals(key, NormalizeKey(b), StringComparison.Ordinal);
    }

    /// <summary>Generates a permanent zero-padded Program Client Number (0011-YYYYMMDD-NNNN).</summary>
    public static string Generate(DateTime registeredDate, string clientId)
    {
        var numeric = PrefixedIdRules.ExtractTrailingDigitsOrDefault(clientId, 1);
        return numeric >= 10_000
            ? $"0011-{registeredDate:yyyyMMdd}-{numeric}"
            : $"0011-{registeredDate:yyyyMMdd}-{numeric:0000}";
    }
}

public static class DateDisplay
{
    public static string Date(DateTime d) => d.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
    public static string Date(DateTime? d) => d?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) ?? "—";
    public static string LocalDate(DateTime? utc) => utc is { } dt ? PhTime.FromUtc(dt).ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) : "—";
    public static string LocalDateTime(DateTime utc) => PhTime.FromUtc(utc).ToString("MM/dd/yyyy HH:mm", CultureInfo.InvariantCulture);
    public static string LocalDateTimeSeconds(DateTime utc) => PhTime.FromUtc(utc).ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
}

public static class MoneyRules
{
    public static decimal? Round(decimal? amount) =>
        amount is { } a ? Math.Round(a, 2, MidpointRounding.AwayFromZero) : null;
}

public static class DateRules
{
    public static void ValidateVisitOrActionDate(List<string> errors, DateTime? value, string label, DateTime today, DateTime? minDate = null, string? minDateLabel = null)
    {
        if (value is null)
        {
            errors.Add($"{label} is required.");
            return;
        }
        var d = value.Value.Date;
        if (d > today.Date)
            errors.Add($"{label} cannot be in the future.");
        else if (d.Year < 2000)
            errors.Add($"{label} is not valid.");
        else if (minDate is { } min && d < min.Date)
            errors.Add($"{label} cannot be before {minDateLabel ?? "the earlier date"}.");
    }
}

public static class AddressHelper
{
    public static string Compose(string? street, string? barangay, string? city, string? province, string? region) =>
        string.Join(", ", new[] { street, barangay, city, province, region }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => Text.NormalizeSpaces(x)));

    public static (string Street, string Barangay, string City, string Province, string Region) Parse(string? rawAddress)
    {
        if (string.IsNullOrWhiteSpace(rawAddress)) return ("", "", "", "", "");
        var parts = rawAddress.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            0 => ("", "", "", "", ""),
            1 => ("", parts[0], "", "", ""),
            2 => ("", parts[0], parts[1], "", ""),
            3 => (parts[0], parts[1], parts[2], "", ""),
            4 => (parts[0], parts[1], parts[2], parts[3], ""),
            _ => (string.Join(", ", parts[..^4]), parts[^4], parts[^3], parts[^2], parts[^1])
        };
    }

    public static (string CompleteAddress, string Street, string Barangay, string City, string Province, string Region) NormalizeAndSync(
        string? completeAddress, string? street, string? barangay, string? city, string? province, string? region)
    {
        var c = Text.NormalizeSpaces(completeAddress);
        var st = Text.NormalizeSpaces(street);
        var b = Text.NormalizeSpaces(barangay);
        var ct = Text.NormalizeSpaces(city);
        var p = Text.NormalizeSpaces(province);
        var r = Text.NormalizeSpaces(region);

        if (st.Length > 0 || b.Length > 0 || ct.Length > 0 || p.Length > 0 || r.Length > 0)
        {
            var composed = Compose(st, b, ct, p, r);
            if (c.Length == 0) c = composed;
        }
        else if (c.Length > 0)
        {
            (st, b, ct, p, r) = Parse(c);
        }

        return (c, st, b, ct, p, r);
    }
}
