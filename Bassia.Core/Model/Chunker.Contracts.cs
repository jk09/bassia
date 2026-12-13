#define CONTRACTS_FULL
namespace Bassia.Core.Model;

using System.Diagnostics.Contracts;
using System.Numerics;
using Bassia.Core.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IChunker"/>, from the <see cref="Chunker"/> and <see cref="ChunkParameters"/> docs and
/// "Architecture" in <c>docs/reference.md</c>. Each message starts with the clause's identifier (catalog:
/// <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(IChunker))]
internal sealed class ChunkerContracts
{
	public ChunkerContracts()
	{
		Dbc.Def(static (IChunker c) => Contract.Invariant(c.Parameters != null
			&& 64 <= c.Parameters.Min && c.Parameters.Min < c.Parameters.Average && c.Parameters.Average < c.Parameters.Max
			&& BitOperations.IsPow2(c.Parameters.Average),
			"CH-1: chunk parameters keep 64 <= min < average < max, with a power-of-two average"));

		Dbc.Def(static (IChunker c, ReadOnlyMemory<byte> data) => c.Cut(data),
			static (IChunker c, ReadOnlyMemory<byte> data) => Contract.Ensures(data.Length > c.Parameters.Min || Contract.Result<int>() == data.Length,
				"CH-2: data no longer than the smallest chunk is one chunk"),
			static (IChunker c, ReadOnlyMemory<byte> data) => Contract.Ensures(data.Length <= c.Parameters.Min
				|| (Contract.Result<int>() > c.Parameters.Min && Contract.Result<int>() <= Math.Min(data.Length, c.Parameters.Max)),
				"CH-3: a cut falls after the smallest chunk and at or before the largest chunk and the end of the data"));

		Dbc.Def(static (IChunker c, ReadOnlyMemory<byte> data) => c.Split(data),
			static (IChunker c, ReadOnlyMemory<byte> data) => Contract.Ensures(ContractFacts.Tiles(Contract.Result<IEnumerable<(int Offset, int Length)>>(), data.Length),
				"CH-4: the chunks tile the buffer: from 0, contiguous, none empty, to its end"),
			static (IChunker c, ReadOnlyMemory<byte> data) => Contract.Ensures(Contract.ForAll(Contract.Result<IEnumerable<(int Offset, int Length)>>(),
				chunk => chunk.Length == c.Cut(data.Slice(chunk.Offset))),
				"CH-5: every chunk is the cut at its offset: cut points depend only on the content from there"));
	}
}
