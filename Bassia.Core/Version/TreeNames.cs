namespace Bassia.Core.Version;

using System.Text;
using Bassia.Core.Contracts;
using Bassia.Core.Model;

/// <summary>The implementation of <see cref="ITreeNames"/>; callers use the <see cref="TreeNames"/> facade.</summary>
public sealed class TreeNameRules : ITreeNames
{
	public string? Problem(string name, IReadOnlyCollection<string> names)
	{
		ArgumentNullException.ThrowIfNull(name);
		ArgumentNullException.ThrowIfNull(names);
		if (Encoding.UTF8.GetByteCount(name) > TreeNames.MaxBytes)
		{
			return $"has a name longer than {TreeNames.MaxBytes} bytes, which no disk can hold";
		}

		// Windows takes ".git." and ".git " for .git, and may call it "git~1": git refuses to check any of them out.
		if (name.TrimEnd('.', ' ').Equals(".git", StringComparison.OrdinalIgnoreCase) || name.Equals("git~1", StringComparison.OrdinalIgnoreCase))
		{
			return "has a name git keeps for itself";
		}

		return names.FirstOrDefault(other => other != name && other.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } twin
			? $"differs only by case from '{twin}', and Windows and macOS cannot hold both"
			: null;
	}
}

/// <summary>
/// The names new entries of a tree may have. A snapshot of a folder can only hold names a disk can; Bassia Studio,
/// imports and merges edit trees directly, so what lands is checked here, wherever it came from.
/// </summary>
public static class TreeNames
{
	/// <summary>The longest name common file systems hold, in UTF-8 bytes.</summary>
	public const int MaxBytes = 255;

	public static ITreeNames Rules { get; } = ContractChecks.Wrap<ITreeNames>(new TreeNameRules());

	/// <summary>
	/// The entries of <paramref name="tree"/> that <paramref name="before"/> does not have and that cannot be there. What
	/// was there before is left alone, so a tree that holds such names can still be repaired. Reads only what differs.
	/// </summary>
	public static async Task<IReadOnlyList<PathConflict>> ProblemsAsync(ObjectAccess objects, ObjectId tree, ObjectId? before, CancellationToken ct = default)
	{
		var problems = new List<PathConflict>();
		await CompareAsync("", tree, before);
		return problems;

		async Task CompareAsync(string folder, ObjectId id, ObjectId? old)
		{
			if (id == old)
			{
				return;
			}

			var entries = (await objects.ReadTreeAsync(id, ct)).Entries;
			var known = old is { } oldId ? await objects.ReadTreeAsync(oldId, ct) : Tree.Empty;
			// Only a folder with twins needs the comparison of every name with every other.
			IReadOnlyCollection<string> names = entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase).Count == entries.Count
				? []
				: entries.Select(entry => entry.Name).ToList();
			foreach (var entry in entries)
			{
				var path = PathNames.Join(folder, entry.Name);
				var was = known.Find(entry.Name);
				if (was is null && Rules.Problem(entry.Name, names) is { } problem)
				{
					problems.Add(new PathConflict(path, "name", "refused", problem));
				}
				else if (entry.Kind == EntryKind.Tree)
				{
					await CompareAsync(path, entry.Id, was?.Kind == EntryKind.Tree ? was.Id : null);
				}
			}
		}
	}

	/// <summary>The same for the paths of a whole tree that is not stored yet.</summary>
	public static IReadOnlyList<PathConflict> ProblemsOf(IEnumerable<string> paths)
	{
		var folders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		foreach (var path in paths)
		{
			// Upwards until a folder that already has the entry: its ancestors do too.
			for (var at = path; at.Length > 0; at = PathNames.Parent(at))
			{
				var parent = PathNames.Parent(at);
				if (!folders.TryGetValue(parent, out var entries))
				{
					folders[parent] = entries = new HashSet<string>(StringComparer.Ordinal);
				}

				if (!entries.Add(PathNames.Name(at)))
				{
					break;
				}
			}
		}

		var problems = new List<PathConflict>();
		foreach (var (folder, entries) in folders)
		{
			IReadOnlyCollection<string> names = entries.ToHashSet(StringComparer.OrdinalIgnoreCase).Count == entries.Count ? [] : entries;
			problems.AddRange(entries.Select(name => (name, problem: Rules.Problem(name, names))).Where(item => item.problem is not null)
				.Select(item => new PathConflict(PathNames.Join(folder, item.name), "name", "refused", item.problem!)));
		}

		return problems.OrderBy(problem => problem.Path, StringComparer.Ordinal).ToList();
	}

	/// <summary>The problems as one sentence, without its full stop.</summary>
	public static string Describe(IReadOnlyList<PathConflict> problems) =>
		string.Join("; ", problems.Take(3).Select(problem => $"'{Short(problem.Path)}' {problem.Detail}")) + (problems.Count > 3 ? $"; and {problems.Count - 3} more" : "");

	private static string Short(string path) => path.Length <= 120 ? path : path[..60] + "..." + path[^40..];
}
