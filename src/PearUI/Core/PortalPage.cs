namespace PearUI.Core;

/// <summary>Which address may be opened as a Wi-Fi network's sign-in page. Plain C# so the tests can link it.</summary>
public static class PortalPage
{
    /// <summary>
    /// The address the network answered with, or <paramref name="asked"/> when it is not a web page. Anyone who runs the network chooses that
    /// answer, and opening it goes through Windows, which would also start a file or another program's link.
    /// </summary>
    public static string From(Uri answer, string asked)
    {
        if (answer == null) return asked;
        if (!answer.IsAbsoluteUri && !Uri.TryCreate(new Uri(asked), answer, out answer)) return asked;
        return answer.Scheme == Uri.UriSchemeHttp || answer.Scheme == Uri.UriSchemeHttps ? answer.AbsoluteUri : asked;
    }
}
