#define CONTRACTS_FULL
namespace Bassia.Core.Version;

using System.Diagnostics.Contracts;

/// <summary>
/// Which paths Bassia records in a workspace: all but its folder's marker and what the ignore rules name, directly or
/// through a folder. Contracts <c>RP-*</c> in <see cref="RecordedPathsContracts"/> (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClass(typeof(RecordedPathsContracts))]
public interface IRecordedPaths
{
	/// <summary>Whether a new file at <paramref name="path"/> would be recorded. (A file mainline holds already stays recorded.)</summary>
	[Pure]
	bool IsRecorded(string path);

	/// <summary>Whether anything new under <paramref name="folder"/> could be recorded.</summary>
	[Pure]
	bool IsRecordedInto(string folder);
}
