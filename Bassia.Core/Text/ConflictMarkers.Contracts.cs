#define CONTRACTS_FULL
namespace Bassia.Core.Text;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IConflictMarkers"/>, from "Pre-reconciled landings and the conflict overview" in
/// <c>docs/reference.md</c>. Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(IConflictMarkers))]
internal sealed class ConflictMarkersContracts
{
	public ConflictMarkersContracts()
	{
		Dbc.Def(static (IConflictMarkers m, string text) => m.HasMarkers(text),
			static (IConflictMarkers m, string text) => Contract.Requires<ArgumentNullException>(text != null, "CM-1: the text is given"),
			static (IConflictMarkers m, string text) => Contract.Ensures(Contract.Result<bool>() == ContractFacts.HasMarkerLine(text),
				"CM-2: a text has markers exactly when one of its lines starts with seven '<', '|' or '>' and a space"));

		Dbc.Def(static (IConflictMarkers m, string? baseText, IReadOnlyList<ConflictSide> sides) => m.Materialize(baseText, sides),
			static (IConflictMarkers m, string? baseText, IReadOnlyList<ConflictSide> sides) =>
				Contract.Requires<ArgumentException>(sides != null && sides.Count >= 2, "CM-3: a conflict has at least two sides"),
			static (IConflictMarkers m, string? baseText, IReadOnlyList<ConflictSide> sides) =>
				Contract.Ensures(m.HasMarkers(Contract.Result<string>()), "CM-4: a conflict written into a folder is always recognized as unresolved"),
			static (IConflictMarkers m, string? baseText, IReadOnlyList<ConflictSide> sides) =>
				Contract.Ensures(Contract.ForAll(sides, side => Contract.Result<string>().Contains(side.Text ?? "", StringComparison.Ordinal))
					&& Contract.Result<string>().Contains(baseText ?? "", StringComparison.Ordinal),
				"CM-5: the text of every side and of the base is in it, unchanged"));
	}
}
