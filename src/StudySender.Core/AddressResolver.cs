namespace StudySender.Core;

public enum AddressMode { FromList = 0, Fixed = 1 }

/// <summary>Sieťové nastavenie inštancie: odkiaľ brať IP a port príjemcu.</summary>
public sealed record InstanceNetwork(AddressMode Mode, string? FixedHost, int? FixedPort);

public sealed record DicomEndpoint(string Host, int Port);

public sealed record ResolveResult(DicomEndpoint? Endpoint, string? Error)
{
    public bool Ok => Endpoint is not null;
}

public static class AddressResolver
{
    public const string MissingAddress = "Príjemca nemá v zozname adresu a pevná adresa routera nie je nastavená.";

    /// <summary>
    /// Režim „podľa zoznamu“: IP a port z účastníka, čo chýba, doplní pevná adresa inštancie
    /// (ePACS: obe zo zoznamu, mDEX: IP zo zoznamu a port z inštancie, T3C: obe z inštancie).
    /// Režim „pevná adresa“: vždy len pevná adresa inštancie.
    /// </summary>
    public static ResolveResult Resolve(Participant recipient, InstanceNetwork network)
    {
        var useList = network.Mode == AddressMode.FromList;
        var host = useList && !string.IsNullOrWhiteSpace(recipient.Host) ? recipient.Host : network.FixedHost;
        var port = useList && recipient.Port is not null ? recipient.Port : network.FixedPort;

        if (string.IsNullOrWhiteSpace(host) || !AeRules.IsValidPort(port))
            return new ResolveResult(null, MissingAddress);
        return new ResolveResult(new DicomEndpoint(host.Trim(), port!.Value), null);
    }
}
