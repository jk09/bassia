#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using Bassia.Core.Model;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IWorkspaceIndex"/>, the workspace registry: from its docs and "Workspace registry" in
/// <c>docs/reference.md</c> (a head and its row change together; listings, lookups by name and stale workspaces come
/// from the rows). Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>). Clauses that
/// read the registry again are sequential (<see cref="ContractChecks.Sequential"/>) and assume it describes its heads.
/// </summary>
[ContractClassFor(typeof(IWorkspaceIndex))]
internal sealed class WorkspaceIndexContracts
{
	public WorkspaceIndexContracts()
	{
		Dbc.Def(static (IWorkspaceIndex w) => Contract.Invariant(!ContractFacts.Sequential || ContractFacts.RegistryConsistent(w),
			"WI-1: a workspace is listed once, among the open or the closed ones by its status"));

		Dbc.Def(static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) => w.AdvanceAsync(expected, next, ct),
			static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(next != null, "WI-2: the arguments are given"),
			static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) =>
				Contract.Requires(!string.IsNullOrEmpty(next.Id) && !next.Head.IsEmpty, "WI-3: a workspace has an id and its head points at an operation"),
			static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) =>
				Contract.Ensures(!Contract.Result<HeadUpdate>().Success || Contract.Result<HeadUpdate>().Current == next.Head,
					"WI-4: a successful swap moves the workspace head to the summary's head and reports it"),
			static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || Contract.Result<HeadUpdate>().Success == (Contract.OldValue(ContractFacts.RowHead(w, next.Id)) == expected),
					"WI-5: a swap succeeds exactly when the workspace head is where the caller expected"),
			static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || !Contract.Result<HeadUpdate>().Success
					|| ContractFacts.IsRow(ContractFacts.Row(w, next.Id), next, Contract.OldValue(ContractFacts.RowCandidate(w, next.Id))),
					"WI-6: a head and its row change together: after a swap the row is the summary, keeping its candidate"),
			static (IWorkspaceIndex w, ObjectId? expected, WorkspaceSummary next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || Contract.Result<HeadUpdate>().Success
					|| Equals(ContractFacts.Row(w, next.Id), Contract.OldValue(ContractFacts.Row(w, next.Id))),
					"WI-7: a stale swap leaves the row as it was"));

		Dbc.Def(static (IWorkspaceIndex w, string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct) =>
				w.AdvanceCandidateAsync(workspace, expected, next, ct),
			static (IWorkspaceIndex w, string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct) =>
				Contract.Requires(!string.IsNullOrEmpty(workspace), "WI-3: a workspace has an id and its head points at an operation"),
			static (IWorkspaceIndex w, string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct) =>
				Contract.Requires(next != null || expected != null, "WI-8: removing a candidate names the head it removes"),
			static (IWorkspaceIndex w, string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct) =>
				Contract.Requires(next == null || (!next.Id.IsEmpty && next.Touched != null), "WI-9: a candidate has an id and its touched paths"),
			static (IWorkspaceIndex w, string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct) =>
				Contract.Ensures(!Contract.Result<HeadUpdate>().Success || Contract.Result<HeadUpdate>().Current == ContractFacts.IdOf(next),
					"WI-10: a successful candidate swap reports the new candidate head, or none once removed"),
			static (IWorkspaceIndex w, string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || !Contract.Result<HeadUpdate>().Success || ContractFacts.Row(w, workspace) == null
					|| ContractFacts.RowCandidate(w, workspace) == ContractFacts.IdOf(next),
					"WI-11: a head and its row change together: after a candidate swap the workspace's row names the new candidate"));

		Dbc.Def(static (IWorkspaceIndex w, string workspace, ObjectId expected, CancellationToken ct) => w.RemoveAsync(workspace, expected, ct),
			static (IWorkspaceIndex w, string workspace, ObjectId expected, CancellationToken ct) =>
				Contract.Requires(!string.IsNullOrEmpty(workspace), "WI-3: a workspace has an id and its head points at an operation"),
			static (IWorkspaceIndex w, string workspace, ObjectId expected, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<bool>() ? ContractFacts.Row(w, workspace) == null
					: Equals(ContractFacts.Row(w, workspace), Contract.OldValue(ContractFacts.Row(w, workspace)))),
					"WI-12: a removed workspace leaves no row; a refused removal changes nothing"),
			static (IWorkspaceIndex w, string workspace, ObjectId expected, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || Contract.OldValue(ContractFacts.Row(w, workspace)) == null
					|| Contract.Result<bool>() == (Contract.OldValue(ContractFacts.RowHead(w, workspace)) == expected),
					"WI-13: a workspace is removed exactly when its head still points at the expected operation"));

		Dbc.Def(static (IWorkspaceIndex w, bool open, int limit, DateTimeOffset? before, CancellationToken ct) => w.ListAsync(open, limit, before, ct),
			static (IWorkspaceIndex w, bool open, int limit, DateTimeOffset? before, CancellationToken ct) =>
				Contract.Requires(limit >= 0, "WI-14: a page has a size"),
			static (IWorkspaceIndex w, bool open, int limit, DateTimeOffset? before, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<IReadOnlyList<WorkspaceSummary>>().Count <= limit
					&& Contract.ForAll(Contract.Result<IReadOnlyList<WorkspaceSummary>>(), summary => summary.IsOpen == open && (before == null || summary.Created < before.Value)),
					"WI-15: a listing holds at most the size asked for, of the status and age asked for"),
			static (IWorkspaceIndex w, bool open, int limit, DateTimeOffset? before, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.DistinctIds(Contract.Result<IReadOnlyList<WorkspaceSummary>>())
					&& (open ? ContractFacts.OldestFirst(Contract.Result<IReadOnlyList<WorkspaceSummary>>()) : ContractFacts.NewestFirst(Contract.Result<IReadOnlyList<WorkspaceSummary>>())),
					"WI-16: open workspaces are listed oldest first, closed ones newest first, each once"));

		Dbc.Def(static (IWorkspaceIndex w, IReadOnlyList<string> ids, CancellationToken ct) => w.GetAsync(ids, ct),
			static (IWorkspaceIndex w, IReadOnlyList<string> ids, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(ids != null && Contract.ForAll(ids, id => id != null), "WI-2: the arguments are given"),
			static (IWorkspaceIndex w, IReadOnlyList<string> ids, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.DistinctIds(Contract.Result<IReadOnlyList<WorkspaceSummary>>())
					&& Contract.ForAll(Contract.Result<IReadOnlyList<WorkspaceSummary>>(), summary => ids.Contains(summary.Id)),
					"WI-17: a lookup by id returns only workspaces asked for, each once"),
			static (IWorkspaceIndex w, IReadOnlyList<string> ids, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.SameIds(Enumerable.Select(Contract.Result<IReadOnlyList<WorkspaceSummary>>(), summary => summary.Id),
					Enumerable.Select(Enumerable.Where(ContractFacts.AllWorkspaces(w), summary => ids.Contains(summary.Id)), summary => summary.Id)),
					"WI-18: a lookup by id leaves out only unknown ids"));

		Dbc.Def(static (IWorkspaceIndex w, string reference, CancellationToken ct) => w.FindAsync(reference, ct),
			static (IWorkspaceIndex w, string reference, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(reference != null, "WI-2: the arguments are given"),
			static (IWorkspaceIndex w, string reference, CancellationToken ct) =>
				Contract.Ensures(Contract.ForAll(Contract.Result<IReadOnlyList<WorkspaceSummary>>(), summary => ContractFacts.Matches(summary, reference))
					&& ContractFacts.OldestFirst(Contract.Result<IReadOnlyList<WorkspaceSummary>>()),
					"WI-19: a reference means a workspace named so, or an open one whose id or name starts with it, oldest first"),
			static (IWorkspaceIndex w, string reference, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.SameIds(Enumerable.Select(Contract.Result<IReadOnlyList<WorkspaceSummary>>(), summary => summary.Id),
					Enumerable.Select(Enumerable.Where(ContractFacts.AllWorkspaces(w), summary => ContractFacts.Matches(summary, reference)), summary => summary.Id)),
					"WI-20: every workspace a reference may mean is found"));

		Dbc.Def(static (IWorkspaceIndex w, long seq, string policyPath, CancellationToken ct) => w.StaleAsync(seq, policyPath, ct),
			static (IWorkspaceIndex w, long seq, string policyPath, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(policyPath != null, "WI-2: the arguments are given"),
			static (IWorkspaceIndex w, long seq, string policyPath, CancellationToken ct) =>
				Contract.Ensures(Enumerable.Count(Enumerable.Distinct(Contract.Result<IReadOnlyList<string>>())) == Contract.Result<IReadOnlyList<string>>().Count,
					"WI-21: a stale workspace is reported once"),
			static (IWorkspaceIndex w, long seq, string policyPath, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.StaleWellFormed(w, Contract.Result<IReadOnlyList<string>>()),
					"WI-22: stale workspaces are open ones, oldest first, and every open one without a candidate is stale"));

		Dbc.Def(static (IWorkspaceIndex w, CancellationToken ct) => w.UnindexedAsync(ct),
			static (IWorkspaceIndex w, CancellationToken ct) =>
				Contract.Ensures(Contract.ForAll(Contract.Result<IReadOnlyList<(HeadName Name, ObjectId Head)>>(), head => head.Name.IsWorkspace || head.Name.IsCandidate),
					"WI-23: only workspace and candidate heads are reported unindexed"));

		Dbc.Def(static (IWorkspaceIndex w, WorkspaceSummary summary, CandidateSummary? candidate, CancellationToken ct) => w.RecordAsync(summary, candidate, ct),
			static (IWorkspaceIndex w, WorkspaceSummary summary, CandidateSummary? candidate, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(summary != null, "WI-2: the arguments are given"),
			static (IWorkspaceIndex w, WorkspaceSummary summary, CandidateSummary? candidate, CancellationToken ct) =>
				Contract.Requires(!string.IsNullOrEmpty(summary.Id) && !summary.Head.IsEmpty, "WI-3: a workspace has an id and its head points at an operation"),
			static (IWorkspaceIndex w, WorkspaceSummary summary, CandidateSummary? candidate, CancellationToken ct) =>
				Contract.Requires(candidate == null || (!candidate.Id.IsEmpty && candidate.Touched != null), "WI-9: a candidate has an id and its touched paths"),
			static (IWorkspaceIndex w, WorkspaceSummary summary, CandidateSummary? candidate, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.IsRow(ContractFacts.Row(w, summary.Id), summary, ContractFacts.IdOf(candidate)),
					"WI-24: a recorded row is the summary with its candidate"));

		Dbc.Def(static (IWorkspaceIndex w, CancellationToken ct) => w.PruneAsync(ct),
			static (IWorkspaceIndex w, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.RowCount(w) <= Contract.OldValue(ContractFacts.RowCount(w)),
					"WI-25: pruning only drops rows"));
	}
}
