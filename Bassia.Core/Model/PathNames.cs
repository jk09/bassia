namespace Bassia.Core.Model;

using System.Text;
using System.Text.RegularExpressions;
using Bassia.Core.Contracts;

/// <summary>
/// Repository paths: forward-slash separated, relative to the root, without a leading or trailing slash. The root is
/// the empty string. Names are case-sensitive bytes; two paths that differ only by case are refused at snapshot because
/// Windows directories cannot hold both. The rules are <see cref="IPathNames"/> (contracts <c>PN-*</c>); this facade
/// forwards to <see cref="Rules"/>, which checks them when <see cref="Contracts.ContractChecks.Enabled"/>.
/// </summary>
public static class PathNames
{
	/// <summary>The path rules every caller goes through: <see cref="PathNameRules"/>, behind a checking proxy when contracts are on.</summary>
	public static IPathNames Rules { get; } = Contracts.ContractChecks.Wrap<IPathNames>(new PathNameRules());

	public static bool IsValidName(string name) => Rules.IsValidName(name);

	/// <summary>A user-supplied path made canonical: backslashes become slashes, surrounding slashes and "./" go.</summary>
	public static string Normalize(string path) => Rules.Normalize(path);

	public static string[] Split(string path) => Rules.Split(path);

	public static string Join(string parent, string name) => Rules.Join(parent, name);

	public static string Parent(string path) => Rules.Parent(path);

	public static string Name(string path) => Rules.Name(path);

	/// <summary>Whether <paramref name="path"/> is <paramref name="prefix"/> itself or inside it. The root contains everything.</summary>
	public static bool IsUnder(string path, string prefix) => Rules.IsUnder(path, prefix);

	/// <summary>Whether two prefixes overlap: one contains the other.</summary>
	public static bool Overlap(string a, string b) => Rules.Overlap(a, b);

	/// <summary>A prefix in its canonical form for leases and policies: normalized, ending with "/" unless it is the root.</summary>
	public static string Prefix(string prefix) => Rules.Prefix(prefix);

	/// <summary>The ancestors of a prefix, root first, excluding the prefix itself ("a/b/" gives "", "a/").</summary>
	public static IEnumerable<string> Ancestors(string prefix) => Rules.Ancestors(prefix);
}

/// <summary>The implementation of <see cref="IPathNames"/>; callers use the <see cref="PathNames"/> facade.</summary>
public sealed class PathNameRules : IPathNames
{
	public bool IsValidName(string name) =>
		name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\', '\0']) < 0;

	public string Normalize(string path)
	{
		var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(part => part != ".").ToList();
		foreach (var part in parts)
		{
			if (!IsValidName(part))
			{
				throw new ArgumentException($"'{path}' is not a valid repository path.");
			}
		}

		return string.Join('/', parts);
	}

	public string[] Split(string path) => path.Length == 0 ? [] : path.Split('/');

	public string Join(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;

	public string Parent(string path)
	{
		var slash = path.LastIndexOf('/');
		return slash < 0 ? "" : path[..slash];
	}

	public string Name(string path)
	{
		var slash = path.LastIndexOf('/');
		return slash < 0 ? path : path[(slash + 1)..];
	}

	public bool IsUnder(string path, string prefix)
	{
		prefix = prefix.TrimEnd('/');
		return prefix.Length == 0 || path == prefix || path.StartsWith(prefix + "/", StringComparison.Ordinal);
	}

	public bool Overlap(string a, string b) => IsUnder(a, b) || IsUnder(b, a);

	public string Prefix(string prefix)
	{
		var normalized = Normalize(prefix);
		return normalized.Length == 0 ? "" : normalized + "/";
	}

	public IEnumerable<string> Ancestors(string prefix)
	{
		var parts = Split(prefix.TrimEnd('/'));
		var current = "";
		var index = 0;
		var loop = ContractChecks.Loop()
			.Invariant(() => 0 <= index && index <= Math.Max(0, parts.Length - 1), "LP-3: the ancestors so far are one per name above the prefix")
			.Invariant(() => current == string.Concat(parts.Take(index).Select(part => part + "/")), "LP-4: the last ancestor is the first names of the prefix, each with its slash")
			.Variant(() => Math.Max(0, parts.Length - 1) - index, "LP-9: one ancestor per iteration until the prefix's parent")
			.Start();
		yield return "";
		while (index < parts.Length - 1)
		{
			current += parts[index] + "/";
			index++;
			yield return current;
			loop.Step();
		}
	}
}

/// <summary>
/// A gitignore-like glob over repository paths: <c>*</c> matches within a name, <c>**</c> across names, <c>?</c> one
/// character. A pattern without a slash matches the name of any path (<c>*.md</c>, <c>bin</c>); a trailing slash
/// matches a directory and everything in it (<c>node_modules/</c>); a pattern with a slash is anchored at the root
/// (<c>docs/**</c>, <c>src/*/Generated/</c>).
/// </summary>
public sealed class PathGlob
{
	private readonly Regex regex;

	public PathGlob(string pattern)
	{
		Pattern = pattern;
		var text = pattern.Replace('\\', '/').Trim();
		var directory = text.EndsWith('/');
		text = text.Trim('/');
		var anchored = text.Contains('/');
		var body = new StringBuilder();
		for (var index = 0; index < text.Length; index++)
		{
			var c = text[index];
			if (c == '*' && index + 1 < text.Length && text[index + 1] == '*')
			{
				index++;
				if (index + 1 < text.Length && text[index + 1] == '/')
				{
					index++;
					body.Append("(?:.*/)?");
				}
				else
				{
					body.Append(".*");
				}
			}
			else if (c == '*')
			{
				body.Append("[^/]*");
			}
			else if (c == '?')
			{
				body.Append("[^/]");
			}
			else
			{
				body.Append(Regex.Escape(c.ToString()));
			}
		}

		var start = anchored ? "^" : "^(?:.*/)?";
		var end = directory ? "/.*$" : "(?:/.*)?$";
		regex = new Regex(start + body + end, RegexOptions.CultureInvariant);
	}

	public string Pattern { get; }

	/// <summary>Whether <paramref name="path"/> (a file path, or a directory path ending in "/") is matched.</summary>
	public bool IsMatch(string path) => regex.IsMatch(path);

	public override string ToString() => Pattern;
}
