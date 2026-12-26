#define CONTRACTS_FULL
namespace Bassia.Core.Version;

using System.Diagnostics.Contracts;

/// <summary>
/// Which names a folder of the monorepo may get, so that every machine can hold it. Contracts <c>TN-*</c> in
/// <see cref="TreeNamesContracts"/> (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClass(typeof(TreeNamesContracts))]
public interface ITreeNames
{
	/// <summary>Why <paramref name="name"/> cannot be a new entry beside <paramref name="names"/> (which may include it), or null when it can.</summary>
	[Pure]
	string? Problem(string name, IReadOnlyCollection<string> names);
}
