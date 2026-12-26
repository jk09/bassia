#define CONTRACTS_FULL
namespace Bassia.Core.Version;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using Bassia.Core.Model;
using Bassia.Core.Workspaces;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IRecordedPaths"/>, from "Workspaces" and the ignore rules in <c>docs/reference.md</c>.
/// Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(IRecordedPaths))]
internal sealed class RecordedPathsContracts
{
	public RecordedPathsContracts()
	{
		Dbc.Def(static (IRecordedPaths r, string path) => r.IsRecorded(path),
			static (IRecordedPaths r, string path) => Contract.Requires<ArgumentNullException>(path != null, "RP-1: the path is given"),
			static (IRecordedPaths r, string path) => Contract.Requires<ArgumentException>(ContractFacts.IsNormalizable(path),
				"RP-2: every name of the path is a valid name"),
			static (IRecordedPaths r, string path) => Contract.Ensures(!Contract.Result<bool>() || PathNames.Normalize(path).ToLowerInvariant() != CheckoutProvider.MarkerName,
				"RP-3: the marker of a workspace's folder is never recorded, in any case"),
			static (IRecordedPaths r, string path) => Contract.Ensures(!Contract.Result<bool>() || r.IsRecordedInto(PathNames.Parent(PathNames.Normalize(path))),
				"RP-4: a file is recorded only in a folder that is recorded into"));

		Dbc.Def(static (IRecordedPaths r, string folder) => r.IsRecordedInto(folder),
			static (IRecordedPaths r, string folder) => Contract.Requires<ArgumentNullException>(folder != null, "RP-5: the folder is given"),
			static (IRecordedPaths r, string folder) => Contract.Requires<ArgumentException>(ContractFacts.IsNormalizable(folder),
				"RP-6: every name of the folder's path is a valid name"),
			static (IRecordedPaths r, string folder) => Contract.Ensures(!Contract.Result<bool>()
				|| ContractFacts.MeaningfulNames(folder).All(name => name.ToLowerInvariant() != ".git" && name.ToLowerInvariant() != ".bassia"),
				"RP-7: nothing under a .git or .bassia folder is ever recorded, in any case"),
			static (IRecordedPaths r, string folder) => Contract.Ensures(PathNames.Normalize(folder).Length > 0 || Contract.Result<bool>(),
				"RP-8: the root is always recorded into"));
	}
}
