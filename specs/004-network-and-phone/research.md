# Decisions

- **Transport** Use direct Kestrel TLS for both tailnet DNS and ordinary HTTPS. For local Compose the container uses explicit TLS with an offline certificate and loopback-only publication so Docker forwarding works without a cleartext wildcard exception. A single advertised origin avoids forwarded-header trust and accidental cleartext proxy exposure. Tailscale supplies reachability only.
- **Upgrade** Anonymous join and open project discovery are incompatible with admission control. Upgrade managed resolution and board routes first, then cut over together and disable v1 routes on v2. Parallel anonymous routes would bypass the gate. Retain the existing membership, inbox and task history.
- **Delegation** Extend the 007 fragment and tab storage with independent write grants. A full human bearer on a phone would expose invitations and administration of sessions. Encode locally to avoid third-party QR disclosure.
- **Limits** One server owns the database. Use process-local counters and cancellable leases instead of a distributed limiter. Persist session invalidation and atomic invitation consumption in SQLite.
