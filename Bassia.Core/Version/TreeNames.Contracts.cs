#define CONTRACTS_FULL
namespace Bassia.Core.Version;

using System.Diagnostics.Contracts;
using System.Text;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="ITreeNames"/>, from "Workspaces" and "Landing on mainline" in <c>docs/reference.md</c>.
/// Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(ITreeNames))]
internal sealed class TreeNamesContracts
{
	public TreeNamesContracts()
	{
		Dbc.Def(static (ITreeNames t, string name, IReadOnlyCollection<string> names) => t.Problem(name, names),
			static (ITreeNames t, string name, IReadOnlyCollection<string> names) => Contract.Requires<ArgumentNullException>(name != null && names != null,
				"TN-1: the name and its neighbours are given"),
			static (ITreeNames t, string name, IReadOnlyCollection<string> names) => Contract.Ensures(
				Encoding.UTF8.GetByteCount(name) <= TreeNames.MaxBytes || Contract.Result<string?>() != null, "TN-2: a name longer than 255 bytes is refused"),
			static (ITreeNames t, string name, IReadOnlyCollection<string> names) => Contract.Ensures(
				!HasTwin(name, names) || Contract.Result<string?>() != null, "TN-3: a name that differs only by case from a neighbour is refused"),
			static (ITreeNames t, string name, IReadOnlyCollection<string> names) => Contract.Ensures(
				!IsGit(name) || Contract.Result<string?>() != null, "TN-4: .git is refused in any case, and so are the names Windows takes for it"),
			static (ITreeNames t, string name, IReadOnlyCollection<string> names) => Contract.Ensures(
				Contract.Result<string?>() == null || HasTwin(name, names) || Encoding.UTF8.GetByteCount(name) > TreeNames.MaxBytes || IsGit(name),
				"TN-5: every other name is accepted"));
	}

	internal static bool IsGit(string name) => name.ToUpperInvariant() == "GIT~1" || name.ToUpperInvariant().TrimEnd('.', ' ') == ".GIT";

	internal static bool HasTwin(string name, IReadOnlyCollection<string> names) =>
		names.Any(other => other != name && string.Equals(other, name, StringComparison.OrdinalIgnoreCase));
}
