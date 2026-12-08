using System.Security.Cryptography;
using F5.Shared;

// Persist only a salted verifier and lockout metadata; grants are in-memory and expire.
sealed record PinVerifier(string Salt,string Hash,int Failures=0,DateTimeOffset? BlockedUntil=null);
sealed record PinGrant(string Hash,DateTimeOffset ExpiresAt);
static class AdminPins {
    internal const int Iterations=600_000;
    internal static bool Valid(string? pin)=>pin is {Length:>=6 and <=10}&&pin.All(ch=>ch is >= '0' and <= '9');
    internal static PinVerifier Create(string pin){
        if(!Valid(pin))throw new ArgumentException("PIN: 6–10 цифр.");
        var salt=RandomNumberGenerator.GetBytes(16);
        return new(Convert.ToHexString(salt),Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(pin,salt,Iterations,HashAlgorithmName.SHA256,32)));
    }
    internal static bool Verify(string pin,PinVerifier verifier){
        if(!Valid(pin))return false;
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(verifier.Hash),Rfc2898DeriveBytes.Pbkdf2(pin,Convert.FromHexString(verifier.Salt),Iterations,HashAlgorithmName.SHA256,32));
    }
    internal static bool ValidSession(string? session)=>session is {Length:64}&&session.All(Uri.IsHexDigit);
    internal static string Hash(string session)=>Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(session)));
}
