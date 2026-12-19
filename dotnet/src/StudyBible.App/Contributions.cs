using System;
using System.Collections.Generic;
using System.Linq;

namespace StudyBible.App;

/// <summary>Kind of a registered contribution (ADR 0009/0020).</summary>
public enum ContributionKind
{
    Layer,
    Pane,
    Action,
    Preset,
}

/// <summary>
/// One contribution descriptor. The id is immutable after publication (SMAPI rule):
/// saved layouts reference it, a rename breaks userdata. Data only, no UI imports.
/// </summary>
public sealed record Contribution(
    string Id,
    ContributionKind Kind,
    IReadOnlyList<string> Requires,
    int Order);

/// <summary>
/// Single registration point for layers, panes, actions and presets. Unknown typeIds
/// are soft-skipped by consumers; a duplicate registration is a developer error and
/// throws, because ids are eternal and a silent overwrite would hide a conflict.
/// Port of lib/workspace/contributions.dart semantics.
/// </summary>
public sealed class ContributionRegistry
{
    private readonly Dictionary<string, Contribution> _items = new(StringComparer.Ordinal);

    public void Register(Contribution contribution)
    {
        if (_items.ContainsKey(contribution.Id))
        {
            throw new ArgumentException("duplicate contribution id: " + contribution.Id, nameof(contribution));
        }
        _items[contribution.Id] = contribution;
    }

    public Contribution? Resolve(string id) => _items.TryGetValue(id, out var c) ? c : null;

    /// <summary>Contributions of one kind in explicit order (order, then id for determinism).</summary>
    public IReadOnlyList<Contribution> OfKind(ContributionKind kind)
    {
        return _items.Values
            .Where(c => c.Kind == kind)
            .OrderBy(c => c.Order)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
    }
}
