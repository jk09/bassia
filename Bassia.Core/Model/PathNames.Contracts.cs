#define CONTRACTS_FULL
namespace Bassia.Core.Model;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IPathNames"/>, from the <see cref="PathNames"/> docs and "Concepts" in
/// <c>docs/reference.md</c>. Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(IPathNames))]
internal sealed class PathNamesContracts
{
	public PathNamesContracts()
	{
		Dbc.Def(static (IPathNames p, string name) => p.IsValidName(name),
			static (IPathNames p, string name) => Contract.Requires<ArgumentNullException>(name != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string name) => Contract.Ensures(Contract.Result<bool>() == ContractFacts.IsValidName(name),
				"PN-2: a valid name is not empty, not '.' or '..', and has no slash, backslash or NUL"));

		Dbc.Def(static (IPathNames p, string path) => p.Normalize(path),
			static (IPathNames p, string path) => Contract.Requires<ArgumentNullException>(path != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string path) => Contract.Requires<ArgumentException>(ContractFacts.IsNormalizable(path),
				"PN-3: only a path whose names are valid (after '.' and empty names go) can be normalized"),
			static (IPathNames p, string path) => Contract.Ensures(ContractFacts.IsCanonicalPath(Contract.Result<string>()),
				"PN-4: a normalized path is canonical: forward slashes, no leading, trailing or doubled slash, no '.' or '..'"),
			static (IPathNames p, string path) => Contract.Ensures(p.Normalize(Contract.Result<string>()) == Contract.Result<string>(),
				"PN-5: normalizing is idempotent"),
			static (IPathNames p, string path) => Contract.Ensures(Contract.Result<string>() == string.Join("/", ContractFacts.MeaningfulNames(path)),
				"PN-6: normalizing keeps the names of the path, in order"));

		Dbc.Def(static (IPathNames p, string path) => p.Split(path),
			static (IPathNames p, string path) => Contract.Requires<ArgumentNullException>(path != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string path) => Contract.Ensures(string.Join("/", Contract.Result<string[]>()) == path,
				"PN-7: the names of a path joined by '/' are the path"),
			static (IPathNames p, string path) => Contract.Ensures((Contract.Result<string[]>().Length == 0) == (path.Length == 0),
				"PN-8: only the root has no names"));

		Dbc.Def(static (IPathNames p, string parent, string name) => p.Join(parent, name),
			static (IPathNames p, string parent, string name) => Contract.Requires<ArgumentNullException>(parent != null && name != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string parent, string name) => Contract.Ensures(!ContractFacts.IsValidName(name)
				|| (p.Parent(Contract.Result<string>()) == parent && p.Name(Contract.Result<string>()) == name),
				"PN-9: a joined path has the parent and name it was joined from"));

		Dbc.Def(static (IPathNames p, string path) => p.Parent(path),
			static (IPathNames p, string path) => Contract.Requires<ArgumentNullException>(path != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string path) => Contract.Ensures(!ContractFacts.IsCanonicalPath(path) || p.Join(Contract.Result<string>(), p.Name(path)) == path,
				"PN-10: a canonical path is its parent joined with its name"));

		Dbc.Def(static (IPathNames p, string path) => p.Name(path),
			static (IPathNames p, string path) => Contract.Requires<ArgumentNullException>(path != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string path) => Contract.Ensures(!Contract.Result<string>().Contains('/'), "PN-11: a name holds no slash"));

		Dbc.Def(static (IPathNames p, string path, string prefix) => p.IsUnder(path, prefix),
			static (IPathNames p, string path, string prefix) => Contract.Requires<ArgumentNullException>(path != null && prefix != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string path, string prefix) => Contract.Ensures(prefix.TrimEnd('/').Length != 0 || Contract.Result<bool>(),
				"PN-12: the root contains everything"),
			static (IPathNames p, string path, string prefix) => Contract.Ensures(path != prefix.TrimEnd('/') || Contract.Result<bool>(),
				"PN-13: a path is under itself"),
			static (IPathNames p, string path, string prefix) => Contract.Ensures(Contract.Result<bool>() == ContractFacts.IsUnder(path, prefix),
				"PN-14: a path is under a prefix when it is the prefix or starts with the prefix and a slash"));

		Dbc.Def(static (IPathNames p, string a, string b) => p.Overlap(a, b),
			static (IPathNames p, string a, string b) => Contract.Requires<ArgumentNullException>(a != null && b != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string a, string b) => Contract.Ensures(Contract.Result<bool>() == (p.IsUnder(a, b) || p.IsUnder(b, a)),
				"PN-15: two prefixes overlap when one contains the other"),
			static (IPathNames p, string a, string b) => Contract.Ensures(Contract.Result<bool>() == p.Overlap(b, a), "PN-16: overlap is symmetric"));

		Dbc.Def(static (IPathNames p, string prefix) => p.Prefix(prefix),
			static (IPathNames p, string prefix) => Contract.Requires<ArgumentNullException>(prefix != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string prefix) => Contract.Requires<ArgumentException>(ContractFacts.IsNormalizable(prefix),
				"PN-3: only a path whose names are valid (after '.' and empty names go) can be normalized"),
			static (IPathNames p, string prefix) => Contract.Ensures(Contract.Result<string>() == "" || Contract.Result<string>().EndsWith('/'),
				"PN-17: a canonical prefix is the root or ends with '/'"),
			static (IPathNames p, string prefix) => Contract.Ensures(Contract.Result<string>().TrimEnd('/') == p.Normalize(prefix),
				"PN-18: a canonical prefix is the normalized path"),
			static (IPathNames p, string prefix) => Contract.Ensures(p.Prefix(Contract.Result<string>()) == Contract.Result<string>(),
				"PN-19: making a prefix canonical is idempotent"));

		Dbc.Def(static (IPathNames p, string prefix) => p.Ancestors(prefix),
			static (IPathNames p, string prefix) => Contract.Requires<ArgumentNullException>(prefix != null, "PN-1: the arguments are strings"),
			static (IPathNames p, string prefix) => Contract.Ensures(Enumerable.First(Contract.Result<IEnumerable<string>>()) == "",
				"PN-20: the ancestors start at the root"),
			static (IPathNames p, string prefix) => Contract.Ensures(prefix.TrimEnd('/').Length == 0
				|| Contract.ForAll(Contract.Result<IEnumerable<string>>(), ancestor => ancestor.TrimEnd('/') != prefix.TrimEnd('/')
					&& prefix.StartsWith(ancestor, StringComparison.Ordinal) && (ancestor == "" || ancestor.EndsWith('/'))),
				"PN-21: the ancestors of a prefix other than the root are proper prefixes of it, each ending with '/'"),
			static (IPathNames p, string prefix) => Contract.Ensures(Enumerable.Count(Contract.Result<IEnumerable<string>>()) == Math.Max(1, p.Split(prefix.TrimEnd('/')).Length),
				"PN-22: a prefix has one ancestor per name above it, the root included"));
	}
}
