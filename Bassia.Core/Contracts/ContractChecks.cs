namespace Bassia.Core.Contracts;

using System.Runtime.CompilerServices;
using ContractCheck;

/// <summary>
/// The switch for Design-by-Contract checking. With checking on (<c>BASSIA_CONTRACTS=1</c>, or <see cref="Enabled"/>
/// set before the objects are made), <see cref="Wrap{T}"/> puts an object behind a ContractCheck
/// <see cref="System.Reflection.DispatchProxy"/> that checks the contracts of <typeparamref name="T"/> on every call
/// (catalog: <c>docs/contracts.md</c>); with it off, the object is returned as it is. Off by default: clauses that read
/// state ask the store again, which costs a round trip on a remote store.
/// </summary>
public static class ContractChecks
{
	/// <summary>The environment variable that turns checking on (<c>1</c> or <c>true</c>).</summary>
	public const string Variable = "BASSIA_CONTRACTS";

	private static readonly ConditionalWeakTable<object, object> Targets = new();

	/// <summary>Whether <see cref="Wrap{T}"/> makes checking proxies: <see cref="Variable"/> is <c>1</c>, <c>true</c> or <c>sequential</c>.</summary>
	public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable(Variable)?.ToLowerInvariant() is "1" or "true" or "sequential";

	/// <summary>
	/// Whether the <em>sequential</em> clauses are checked too: those that ask the store again (a head before and after
	/// a swap, a second read of an object, the live leases). Each costs a round trip, blocking a thread on a remote
	/// store, and they hold only while nothing else writes the store - so they are off unless <see cref="Variable"/> is
	/// <c>sequential</c>; the single-threaded property tests turn them on. A sequential clause holds vacuously while
	/// this is off: <c>BASSIA_CONTRACTS=1</c> checks only clauses over a call's arguments and result.
	/// </summary>
	public static bool Sequential { get; set; } = Environment.GetEnvironmentVariable(Variable)?.ToLowerInvariant() is "sequential";

	/// <summary>
	/// <paramref name="target"/> behind a contract-checking proxy of <typeparamref name="T"/> when checking is on and
	/// <typeparamref name="T"/> has contracts; otherwise <paramref name="target"/> itself. A proxy is not wrapped twice.
	/// </summary>
	public static T Wrap<T>(T target) where T : class
	{
		ArgumentNullException.ThrowIfNull(target);
		if (!Enabled || Targets.TryGetValue(target, out _) || !Dbc.HasContracts(typeof(T)))
		{
			return target;
		}

		var proxy = Dbc.Make(target);
		Targets.AddOrUpdate(proxy, target);
		return proxy;
	}

	/// <summary>
	/// The contract of a loop - Eiffel's loop invariants and loop variant (<see cref="Dbc.Loop(bool, string, string, int)"/>),
	/// checked when <see cref="Enabled"/> or <see cref="Sequential"/> is on and never evaluated otherwise. Declare the
	/// clauses, call <see cref="LoopContract.Start"/> before the loop and <see cref="LoopContract.Step"/> at the end of
	/// each iteration. Tags carry the clause's identifier (<c>LP-*</c> in <c>docs/contracts.md</c>).
	/// </summary>
	public static LoopContract Loop(
		[CallerMemberName] string member = "",
		[CallerFilePath] string file = "",
		[CallerLineNumber] int line = 0) => Dbc.Loop(LoopsChecked, member, file, line);

	/// <summary>
	/// Whether <see cref="Loop"/> contracts are checked. Hot paths test it first and build no loop contract when it is
	/// off: <c>LoopContract? loop = ContractChecks.LoopsChecked ? ContractChecks.Loop()...Start() : null;</c> and
	/// <c>loop?.Step();</c>.
	/// </summary>
	public static bool LoopsChecked => Enabled || Sequential;

	/// <summary>The object a proxy made by <see cref="Wrap{T}"/> checks, or <paramref name="value"/> itself.</summary>
	public static object Unwrap(object value) => Targets.TryGetValue(value, out var target) ? target : value;

	/// <summary>
	/// An optional capability of a store (<c>IObjectBatchWriter</c>, <c>IObjectPrefetcher</c>, ...): a proxy implements
	/// only its contract interface, so the capability is looked up on the object it checks.
	/// </summary>
	public static TCapability? Capability<TCapability>(object? value) where TCapability : class =>
		value is null ? null : value as TCapability ?? Unwrap(value) as TCapability;
}
