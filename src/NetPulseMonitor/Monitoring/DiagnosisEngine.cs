namespace NetPulseMonitor.Monitoring;

public static class DiagnosisEngine
{
    public const double PacketLossThresholdPercent = 25;
    public const double JitterThresholdMs = 50;

    public static Diagnosis Diagnose(ProbeSnapshot probe)
    {
        if (!probe.InterfaceUp)
            return new(FailureReason.LocalAdapter, false, "No active network connection",
                "No active Ethernet or Wi-Fi connection was found. Check the network adapter, cable, or Wi-Fi connection.", "high");

        if (string.IsNullOrWhiteSpace(probe.GatewayAddress))
            return new(FailureReason.LocalAdapter, false, "No default gateway",
                "The computer did not receive a default gateway. DHCP, the network cable, Wi-Fi, or adapter configuration may be at fault.", "high");

        if (probe.DnsReachable && probe.HttpReachable && IsQualityDegraded(probe))
        {
            var loss = probe.PacketLossPercent is >= PacketLossThresholdPercent
                ? $"{probe.PacketLossPercent:0.#}% packet loss"
                : null;
            var jitter = probe.JitterMs is >= JitterThresholdMs
                ? $"{probe.JitterMs:0.#} ms jitter"
                : null;
            var evidence = string.Join(" and ", new[] { loss, jitter }.Where(value => value is not null));
            return new(FailureReason.ConnectionQuality, false, "Unstable connection quality detected",
                $"The internet is reachable, but the ICMP quality burst measured {evidence}. This can interrupt games, voice chat, and other real-time traffic even when websites still load.", "high");
        }

        // Some routers and public endpoints deliberately ignore ICMP. Successful DNS and HTTP
        // checks are stronger evidence than a failed ping, so they take precedence.
        if (probe.DnsReachable && probe.HttpReachable)
            return new(FailureReason.Healthy, true, "Internet connected",
                probe.PublicIpReachable
                    ? "The local network, public IP route, DNS resolution, and web access are working."
                    : "DNS resolution and web access are working. ICMP echo replies may be blocked.", "high");

        if (probe.PublicIpReachable && !probe.DnsReachable)
            return new(FailureReason.Dns, false, "DNS resolution failed",
                "The internet is reachable by IP address, but domain names cannot be resolved. The configured DNS server, router DNS forwarding, or a custom DNS setting may be at fault.", "high");

        if (probe.PublicIpReachable && !probe.HttpReachable)
            return new(FailureReason.WebAccess, false, "Web access could not be verified",
                "The internet is reachable by IP address, but the tiny HTTP connectivity checks failed. A captive portal, firewall, filtering software, or an upstream web-routing issue may be involved.", "medium");

        if (!probe.GatewayReachable)
            return new(FailureReason.Gateway, false, "Gateway or local network unreachable",
                $"The computer is connected to a network, but its default gateway ({probe.GatewayAddress}) is not responding. The router, modem, Ethernet cable, or Wi-Fi link is the most likely failure domain.", "high");

        if (!probe.PublicIpReachable)
            return new(FailureReason.IspOrUpstream, false, "ISP or upstream network unreachable",
                "The local gateway is reachable, but the public internet probe is not. The modem WAN link, internet service provider, or an upstream regional network may be at fault.", "high");

        if (!probe.DnsReachable)
            return new(FailureReason.Dns, false, "DNS resolution failed",
                "The internet is reachable by IP address, but domain names cannot be resolved. The configured DNS server or router DNS forwarding may be at fault.", "high");

        if (!probe.HttpReachable)
            return new(FailureReason.WebAccess, false, "Web access could not be verified",
                "The local network, gateway, public route, and DNS are working, but the tiny HTTP connectivity checks failed. A captive portal, firewall, or short upstream issue may be involved.", "medium");

        return new(FailureReason.Healthy, true, "Internet connected",
            "The local network, gateway, public IP route, DNS resolution, and web access are working.", "high");
    }

    private static bool IsQualityDegraded(ProbeSnapshot probe) =>
        probe.PacketLossPercent is >= PacketLossThresholdPercent
        || probe.JitterMs is >= JitterThresholdMs;
}
