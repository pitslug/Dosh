using System.Net;
using Budgeting.Api.SameAccount;

namespace Budgeting.Api.Tests.SameAccount;

/// <summary>Windows as the rule sees it, made up: one connection, held by <see cref="ProcessId"/>, run by <see cref="AccountSid"/>.</summary>
internal sealed class FakePeers : IPeers
{
    public const string Me = "S-1-5-21-1-2-3-1001";
    public const string SomeoneElse = "S-1-5-21-1-2-3-1002";

    public string? OwnAccountSid { get; set; } = Me;
    public int? ProcessId { get; set; } = 4242;

    /// <summary>What the second and later reads of the table say, when that differs from the first.</summary>
    public Func<int?>? LaterProcessId { get; set; }

    public bool ProgramExists { get; set; } = true;
    public string? AccountSid { get; set; } = Me;
    public bool InstalledSystemService { get; set; }
    public Exception? Throws { get; set; }

    public List<(IPEndPoint Client, IPEndPoint Server)> Asked { get; } = [];
    public int Held { get; private set; }

    /// <summary>For each read of the table, whether the program was held open at the time.</summary>
    public List<bool> HeldAtRead { get; } = [];

    public int? ClientProcess(IPEndPoint client, IPEndPoint server)
    {
        if (Throws is not null) throw Throws;
        lock (Asked)
        {
            Asked.Add((client, server));
            HeldAtRead.Add(Held > 0);
            return Asked.Count > 1 && LaterProcessId is not null ? LaterProcessId() : ProcessId;
        }
    }

    public IPeerProgram? Open(int processId) => ProgramExists ? new Program(this) : null;

    public bool IsInstalledSystemService(int processId) => InstalledSystemService;

    private sealed class Program : IPeerProgram
    {
        private readonly FakePeers _owner;
        public Program(FakePeers owner) { _owner = owner; _owner.Held++; }
        public string? AccountSid => _owner.AccountSid;
        public void Dispose() => _owner.Held--;
    }
}
