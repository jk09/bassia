namespace Bassia.Cli;

using System.CommandLine;

/// <summary>
/// "Did you mean ...?" for a command line that names no command, subcommand or switch: a subcommand given without its
/// group (<c>bassia land</c>), or else the closest names by edit distance. Each answer starts with a space and is
/// empty when nothing is close, so it can be appended to an error.
/// </summary>
internal static class Suggestions
{
	private const int Most = 3;

	public static string ForCommand(string name)
	{
		var groups = CommandTable.Root.Subcommands.OfType<BassiaCommand>().ToList();
		var nested = groups.Where(group => group.IsGroup).SelectMany(group => group.Nested).ToList();
		var exact = nested.Where(command => command.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(command => command.FullName).ToList();
		var found = exact.Count > 0 ? exact : Nearest(name, groups.Select(command => command.Name));
		if (found.Count == 0)
		{
			var close = Nearest(name, nested.Select(command => command.Name).Distinct());
			found = nested.Where(command => close.Contains(command.Name)).Select(command => command.FullName).ToList();
		}

		return Ask(found.Select(command => $"'bassia {command}'"));
	}

	public static string ForSubcommand(BassiaCommand group, string name) =>
		Ask(Nearest(name, group.Nested.Select(command => command.Name)).Select(command => $"'bassia {group.FullName} {command}'"));

	public static string ForSwitch(BassiaCommand command, string name) =>
		Ask(Nearest(name.TrimStart('-'), command.VisibleSwitches.Select(option => option.SwitchName())).Select(option => $"-{option}"));

	private static string Ask(IEnumerable<string> found)
	{
		var shown = found.Take(Most).ToList();
		return shown.Count == 0 ? "" : $" Did you mean {string.Join(" or ", shown)}?";
	}

	/// <summary>The names closest to <paramref name="name"/>, if any is within a third of its length (at least one edit).</summary>
	internal static IReadOnlyList<string> Nearest(string name, IEnumerable<string> names)
	{
		var given = name.ToLowerInvariant();
		var allowed = given.Length < 3 ? 0 : Math.Max(1, given.Length / 3); // two letters are close to everything
		var ranked = names.Select(candidate => (Name: candidate, Distance: Distance(given, candidate.ToLowerInvariant())))
			.Where(item => item.Distance <= allowed && item.Distance < item.Name.Length).ToList();
		var best = ranked.Count == 0 ? 0 : ranked.Min(item => item.Distance);
		return ranked.Where(item => item.Distance == best).Select(item => item.Name).ToList();
	}

	/// <summary>How many single-character insertions, deletions, replacements and swaps of neighbours turn one word into the other.</summary>
	internal static int Distance(string a, string b)
	{
		var rows = new int[a.Length + 1, b.Length + 1];
		for (var i = 0; i <= a.Length; i++)
		{
			for (var j = 0; j <= b.Length; j++)
			{
				if (i == 0 || j == 0)
				{
					rows[i, j] = i + j;
					continue;
				}

				var cost = a[i - 1] == b[j - 1] ? 0 : 1;
				rows[i, j] = Math.Min(Math.Min(rows[i - 1, j] + 1, rows[i, j - 1] + 1), rows[i - 1, j - 1] + cost);
				if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
				{
					rows[i, j] = Math.Min(rows[i, j], rows[i - 2, j - 2] + 1);
				}
			}
		}

		return rows[a.Length, b.Length];
	}
}
