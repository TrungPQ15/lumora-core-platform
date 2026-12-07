using System.Collections.Concurrent;
using Lumora.Core.Application.Features.Ontology.Language;

namespace Lumora.Core.Application.Features.Agents.Runtime;

/// <summary>
/// Published versions never change, so their parsed model is shared across replies (singleton). The key includes the
/// pack's last update so a renamed pack is read again. Bounded: the oldest entries leave first.
/// </summary>
public sealed class OntologyModelCache
{
    public const int MaxEntries = 256;
    private readonly ConcurrentDictionary<(Guid VersionId, long PackUpdatedAt), OntologyModel> _models = new();
    private readonly ConcurrentQueue<(Guid VersionId, long PackUpdatedAt)> _order = new();

    public int Count => _models.Count;

    public bool TryGet(Guid versionId, DateTime packUpdatedAt, out OntologyModel model) =>
        _models.TryGetValue((versionId, packUpdatedAt.Ticks), out model!);

    public void Set(Guid versionId, DateTime packUpdatedAt, OntologyModel model)
    {
        var key = (versionId, packUpdatedAt.Ticks);
        if (!_models.TryAdd(key, model)) return;
        _order.Enqueue(key);
        while (_models.Count > MaxEntries && _order.TryDequeue(out var oldest)) _models.TryRemove(oldest, out _);
    }
}
