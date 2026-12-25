using System.Security.Cryptography;

namespace JobAgent.Core;

/// <summary>Login details. ToString is redacted so a password cannot reach a log by accident.</summary>
public sealed class LoginSecret(string userName, string password)
{
    public string UserName { get; } = userName;
    public string Password { get; } = password;
    public override string ToString() => "LoginSecret(redacted)";
}

/// <summary>Stores secrets by exact site address.</summary>
public interface ISecretStore
{
    void Save(string site, LoginSecret secret);
    LoginSecret? Find(string site);
    void Delete(string site);
    void DeleteAll();
}

public static class PasswordGenerator
{
    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Digits = "23456789";
    private const string Symbols = "!@#$%*-_";

    public static string Create(int length = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 12);
        var chars = new char[length];
        // One of each kind, because most career sites require it.
        chars[0] = Pick(Lower);
        chars[1] = Pick(Upper);
        chars[2] = Pick(Digits);
        chars[3] = Pick(Symbols);
        for (var i = 4; i < length; i++) chars[i] = Pick(Lower + Upper + Digits + Symbols);
        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    private static char Pick(string from) => from[RandomNumberGenerator.GetInt32(from.Length)];
}
