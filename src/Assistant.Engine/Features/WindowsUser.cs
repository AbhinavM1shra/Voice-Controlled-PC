using System.Runtime.InteropServices;
using global::Windows.Security.Credentials.UI;

namespace Assistant.Voice;

/// <summary>Windows' own question for a PIN, face or fingerprint ("Windows Hello").</summary>
public static class WindowsUser
{
    /// <param name="window">The window that the question belongs to.</param>
    /// <param name="why">For the user, in that question.</param>
    /// <returns>Null: it is them; or why that is not known, for the user.</returns>
    public static async Task<string?> ConfirmAsync(nint window, string why)
    {
        try
        {
            var can = await UserConsentVerifier.CheckAvailabilityAsync();
            if (can != UserConsentVerifierAvailability.Available)
            {
                return can switch
                {
                    UserConsentVerifierAvailability.NotConfiguredForUser or UserConsentVerifierAvailability.DeviceNotPresent => "Windows has no PIN, face or fingerprint for you yet. You can set one up in Windows Settings.",
                    UserConsentVerifierAvailability.DisabledByPolicy => "Your company has turned this off in Windows.",
                    _ => "Windows is busy. Try again in a moment.",
                };
            }
            return await UserConsentVerifierInterop.RequestVerificationForWindowAsync(window, why) switch
            {
                UserConsentVerificationResult.Verified => null,
                UserConsentVerificationResult.Canceled => "Windows was not asked to the end. Try again when you’re ready.",
                UserConsentVerificationResult.RetriesExhausted => "That was tried too often. Lock this PC, sign in again, and try once more.",
                _ => "Windows could not confirm that it’s you.",
            };
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            return $"Windows could not be asked. {e.Message}";
        }
    }
}
