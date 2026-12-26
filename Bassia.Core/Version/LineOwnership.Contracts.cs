#define CONTRACTS_FULL
namespace Bassia.Core.Version;

using System.Diagnostics.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="ILineOwnership"/>, from "Lines" in <c>docs/reference.md</c>. Each message starts with the
/// clause's identifier (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(ILineOwnership))]
internal sealed class LineOwnershipContracts
{
	public LineOwnershipContracts()
	{
		Dbc.Def(static (ILineOwnership o, IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths) => o.Owned(lines, paths),
			static (ILineOwnership o, IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths) => Contract.Requires<ArgumentNullException>(
				lines != null && paths != null, "LO-1: the lines and paths are given"),
			static (ILineOwnership o, IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths) => Contract.Ensures(
				Contract.Result<IReadOnlyList<OwnedPath>>().Select(owned => owned.Path).SequenceEqual(paths.Where(path => lines.Any(line => line.Subtree.Owns(path)))),
				"LO-2: exactly the paths a line owns are reported, in order"),
			static (ILineOwnership o, IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths) => Contract.Ensures(
				Contract.Result<IReadOnlyList<OwnedPath>>().All(owned => lines.Contains(owned.Line) && owned.Line.Subtree.Owns(owned.Path)),
				"LO-3: the line reported for a path is an open one that owns it"),
			static (ILineOwnership o, IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths) => Contract.Ensures(
				Contract.Result<IReadOnlyList<OwnedPath>>().All(owned => owned.Path != RepoPolicy.FileName), "LO-4: no line owns the root's .bassia.toml"));
	}
}
