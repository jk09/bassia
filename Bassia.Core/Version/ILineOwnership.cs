#define CONTRACTS_FULL
namespace Bassia.Core.Version;

using System.Diagnostics.Contracts;
using Bassia.Core.Workspaces;

/// <summary>An open line as the ownership rule sees it: its name and the context-spec whose writable part it owns.</summary>
public sealed record OpenLine(string Name, ContextSpec Subtree);

/// <summary>A path that an open line owns.</summary>
public sealed record OwnedPath(string Path, OpenLine Line);

/// <summary>
/// Which paths mainline takes only from an open line. Contracts <c>LO-*</c> in <see cref="LineOwnershipContracts"/>
/// (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClass(typeof(LineOwnershipContracts))]
public interface ILineOwnership
{
	/// <summary>Those of <paramref name="paths"/> that one of <paramref name="lines"/> owns, in order, each with the first line that does.</summary>
	[Pure]
	IReadOnlyList<OwnedPath> Owned(IReadOnlyList<OpenLine> lines, IReadOnlyCollection<string> paths);
}
