#define CONTRACTS_FULL
namespace Bassia.Core.Text;

using System.Diagnostics.Contracts;

/// <summary>One side of a conflict as text; null when the side has no text (deleted, or not a file).</summary>
public sealed record ConflictSide(string Label, string? Text);

/// <summary>
/// The markers a conflict is written with in a workspace's folder, and whether a text still holds any: a file that was
/// a conflict stays unresolved while a marker line is left in it. Contracts <c>CM-*</c> in
/// <see cref="ConflictMarkersContracts"/> (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClass(typeof(ConflictMarkersContracts))]
public interface IConflictMarkers
{
	/// <summary>The conflict as one text: the first side, the base, then the other sides, each after its marker line.</summary>
	[Pure]
	string Materialize(string? baseText, IReadOnlyList<ConflictSide> sides);

	/// <summary>
	/// Whether <paramref name="text"/> has a marker line that only a conflict has: one starting with seven <c>&lt;</c>,
	/// <c>|</c> or <c>&gt;</c> and a space. A line of <c>=</c> alone does not count: it also underlines headings.
	/// </summary>
	[Pure]
	bool HasMarkers(string text);
}
