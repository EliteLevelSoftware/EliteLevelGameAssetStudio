namespace EliteLevel.AssetStudio.Geometry;

/// <summary>Evaluates c0 + c1·t + … for a polynomial of degree at most 5.</summary>
public static class Polynomial
{
    public const int MaxDegree = 5;

    public static float Evaluate(ReadOnlySpan<float> coefficients, float t)
    {
        var value = 0f;
        var power = 1f;
        var count = Math.Min(coefficients.Length, MaxDegree + 1);
        for (var i = 0; i < count; i++)
        {
            value += coefficients[i] * power;
            power *= t;
        }

        return value;
    }
}
