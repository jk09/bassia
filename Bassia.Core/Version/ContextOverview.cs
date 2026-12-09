namespace Bassia.Core.Version;

using Bassia.Core.Model;
using Bassia.Core.Workspaces;

/// <summary>An open line or workspace with its context-spec, and how many of mainline's files it may write and read.</summary>
public sealed record ContextEntry(WorkspaceState State, ContextSpec Spec, WorkspaceState? Line, int WritableFiles, int ReadOnlyFiles)
{
	public string Kind => State.Record.IsLine ? WorkspaceKind.Line : "workspace";
}

/// <summary>Kinds of <see cref="ContextOverlap"/>, worst first.</summary>
public static class OverlapKind
{
	/// <summary>Two lines own the same files (line creation refuses this; an older or forced state can still show it).</summary>
	public const string Lines = "lines";

	/// <summary>A workspace not on a line may write files that line owns: mainline rejects its landing there.</summary>
	public const string Blocked = "blocked";

	/// <summary>Both may write the same files: their landings may conflict.</summary>
	public const string Write = "write";

	/// <summary>Only one may write files the other reads: the reader's view may go stale.</summary>
	public const string Read = "read";

	public static int Rank(string kind) => kind switch { Lines => 0, Blocked => 1, Write => 2, _ => 3 };
}

/// <summary>
/// Where two context-specs overlap on mainline's files: <see cref="BothWrite"/> files both may write,
/// <see cref="AWritesBReads"/> and <see cref="BWritesAReads"/> files one writes and the other only reads; up to
/// <see cref="ContextOverview.Examples"/> example paths each.
/// </summary>
public sealed record ContextOverlap(string Kind, ContextEntry A, ContextEntry B, int BothWrite, IReadOnlyList<string> BothWriteExamples,
	int AWritesBReads, IReadOnlyList<string> AWritesBReadsExamples, int BWritesAReads, IReadOnlyList<string> BWritesAReadsExamples);

/// <summary>What one line or workspace may do with a path: <c>write</c>, <c>read</c> or nothing.</summary>
public sealed record PathAccess(ContextEntry Entry, string Access);

/// <summary>Every open context-spec at mainline's head, and the overlaps between the narrowed ones.</summary>
public sealed record ContextOverviewResult(long Seq, int Files, IReadOnlyList<ContextEntry> Entries, IReadOnlyList<ContextOverlap> Overlaps)
{
	/// <summary>Open workspaces whose spec is the whole monorepo: listed, but not paired.</summary>
	public int Unnarrowed => Entries.Count(entry => entry.Spec.IsAll);

	/// <summary>Who may write and who may read <paramref name="path"/>.</summary>
	public IReadOnlyList<PathAccess> Lookup(string path)
	{
		path = path.Trim().Trim('/');
		return Entries.Select(entry => new PathAccess(entry, entry.Spec.IsWritable(path) ? "write" : entry.Spec.IsReadOnly(path) ? "read" : ""))
			.Where(access => access.Access.Length > 0).OrderBy(access => access.Access == "write" ? 0 : 1).ThenBy(access => access.Entry.State.Name, StringComparer.Ordinal)
			.ToList();
	}
}

/// <summary>
/// Keeps track of every open line's and workspace's context-spec and where they overlap (bassia-fd0e93c7). Overlap is
/// measured on mainline's files at its head, as line creation's check is: rules with globs, exclusions and read-only
/// marks cannot be intersected reliably, and files are what landings collide on. A workspace and the workspace or line
/// it is stacked on are not an overlap (it inherits their spec); specs of the whole monorepo are not paired.
/// </summary>
public sealed class ContextOverview(Repository repo)
{
	public const int Examples = 5;

	public async Task<ContextOverviewResult> ComputeAsync(CancellationToken ct = default)
	{
		var main = await repo.GetMainAsync(ct);
		var summaries = await repo.Workspaces.ListAsync(true, ct: ct);
		var states = (await repo.StatesAsync(summaries, ct)).Where(state => state.IsOpen).OrderBy(state => state.Record.Created)
			.ThenBy(state => state.Name, StringComparer.Ordinal).ToList();
		var byId = states.ToDictionary(state => state.Id, StringComparer.Ordinal);

		WorkspaceState? LineOf(WorkspaceState state)
		{
			for (var parent = state.Record.Parent; parent is not null && byId.TryGetValue(parent, out var up); parent = up.Record.Parent)
			{
				if (up.Record.IsLine)
				{
					return up;
				}
			}

			return null;
		}

		var specs = states.Select(state => (State: state, Spec: ContextSpec.Of(state.Record.Context))).ToList();
		var narrowed = specs.Where(item => !item.Spec.IsAll).ToList();

		// Mainline's files once, descending only where some spec may hold something (everything when one is whole).
		var files = (await repo.Trees.DiffAsync(null, main.Tree, "", dir => specs.Any(item => item.Spec.MayContainUnder(dir)), ct))
			.Where(change => change.New is { } leaf && leaf.Kind != EntryKind.Tree).Select(change => change.Path).ToList();

		var writes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		var reads = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		var entries = new List<ContextEntry>();
		foreach (var (state, spec) in specs)
		{
			var write = files.Where(spec.Owns).ToHashSet(StringComparer.Ordinal);
			if (spec.IsAll)
			{
				write = files.Where(path => path != RepoPolicy.FileName).ToHashSet(StringComparer.Ordinal);
			}

			var read = files.Where(path => path != RepoPolicy.FileName && spec.IsReadOnly(path)).ToHashSet(StringComparer.Ordinal);
			writes[state.Id] = write;
			reads[state.Id] = read;
			entries.Add(new ContextEntry(state, spec, LineOf(state), write.Count, read.Count));
		}

		var entryOf = entries.ToDictionary(entry => entry.State.Id, StringComparer.Ordinal);
		bool Stacked(WorkspaceState child, WorkspaceState ancestor)
		{
			for (var parent = child.Record.Parent; parent is not null && byId.TryGetValue(parent, out var up); parent = up.Record.Parent)
			{
				if (up.Id == ancestor.Id)
				{
					return true;
				}
			}

			return false;
		}

		var overlaps = new List<ContextOverlap>();
		for (var i = 0; i < narrowed.Count; i++)
		{
			for (var j = i + 1; j < narrowed.Count; j++)
			{
				var a = entryOf[narrowed[i].State.Id];
				var b = entryOf[narrowed[j].State.Id];
				if (Stacked(a.State, b.State) || Stacked(b.State, a.State))
				{
					continue;
				}

				var both = Sorted(writes[a.State.Id].Where(writes[b.State.Id].Contains));
				var aReads = Sorted(writes[b.State.Id].Where(reads[a.State.Id].Contains));
				var bReads = Sorted(writes[a.State.Id].Where(reads[b.State.Id].Contains));
				if (both.Count + aReads.Count + bReads.Count == 0)
				{
					continue;
				}

				var aLine = a.State.Record.IsLine;
				var bLine = b.State.Record.IsLine;
				var kind = both.Count == 0 ? OverlapKind.Read
					: aLine && bLine ? OverlapKind.Lines
					: (aLine && b.Line?.Id != a.State.Id) || (bLine && a.Line?.Id != b.State.Id) ? OverlapKind.Blocked
					: OverlapKind.Write;
				overlaps.Add(new ContextOverlap(kind, a, b, both.Count, both.Take(Examples).ToList(), bReads.Count, bReads.Take(Examples).ToList(),
					aReads.Count, aReads.Take(Examples).ToList()));
			}
		}

		return new ContextOverviewResult(main.Seq, files.Count, entries,
			overlaps.OrderBy(overlap => OverlapKind.Rank(overlap.Kind)).ThenByDescending(overlap => overlap.BothWrite)
				.ThenByDescending(overlap => overlap.AWritesBReads + overlap.BWritesAReads).ToList());
	}

	private static List<string> Sorted(IEnumerable<string> paths) => paths.Order(StringComparer.Ordinal).ToList();
}
