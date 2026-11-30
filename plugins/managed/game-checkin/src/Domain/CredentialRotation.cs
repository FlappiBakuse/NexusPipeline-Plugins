using System.Text;

namespace NexusPipeline.Extensions.GameCheckIn;

internal static class CredentialRotation
{
    internal static bool CanRotate(string field, ReadOnlySpan<char> before, ReadOnlySpan<char> after)
    {
        if (field != "tajiduo") return false;
        var previousBytes = new byte[Encoding.UTF8.GetByteCount(before)]; Encoding.UTF8.GetBytes(before, previousBytes);
        var replacementBytes = new byte[Encoding.UTF8.GetByteCount(after)]; Encoding.UTF8.GetBytes(after, replacementBytes);
        try
        {
            using var previous = CredentialMaterial.Decode(previousBytes); using var replacement = CredentialMaterial.Decode(replacementBytes);
            if (previous.Source != replacement.Source || previous.MaskedAccount != replacement.MaskedAccount || previous.Web != replacement.Web || previous.Web is not null) return false;
            var old = TajiduoCredential.Read(previous); var next = TajiduoCredential.Read(replacement);
            return old.Uid == next.Uid && old.DeviceId == next.DeviceId && old.RoleId == next.RoleId &&
                old.SdkToken == next.SdkToken && old.SdkUid == next.SdkUid;
        }
        catch (Exception error) when (error is CheckInFailure or System.Text.Json.JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentException) { return false; }
        finally { Array.Clear(previousBytes); Array.Clear(replacementBytes); }
    }
}
