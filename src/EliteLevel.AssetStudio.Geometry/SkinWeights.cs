namespace EliteLevel.AssetStudio.Geometry;

public readonly record struct Influence(int Joint, float Weight);

/// <summary>Keeps the four strongest influences, merges duplicates, and renormalises in float.</summary>
public static class SkinWeights
{
    public static (int J0, int J1, int J2, int J3, float W0, float W1, float W2, float W3) TopFour(IEnumerable<Influence> influences)
    {
        var summed = new Dictionary<int, float>();
        foreach (var influence in influences)
        {
            if (influence.Weight == 0f)
            {
                continue;
            }

            summed[influence.Joint] = summed.TryGetValue(influence.Joint, out var have) ? have + influence.Weight : influence.Weight;
        }

        var ranked = summed.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).Take(4).ToArray();
        Span<int> joints = stackalloc int[4];
        Span<float> weights = stackalloc float[4];
        var total = 0f;
        for (var i = 0; i < ranked.Length; i++)
        {
            joints[i] = ranked[i].Key;
            weights[i] = ranked[i].Value;
            total += ranked[i].Value;
        }

        if (total > 0f)
        {
            for (var i = 0; i < 4; i++)
            {
                weights[i] /= total;
            }
        }

        return (joints[0], joints[1], joints[2], joints[3], weights[0], weights[1], weights[2], weights[3]);
    }
}
