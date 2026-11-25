// Semantic Anchor [Theme JSON safety SSOT]: Both portable and legacy import paths
// share the supported renderer list and finite numeric validation. Seeds are signed Int32.
using System;
using System.IO;
using System.Text.Json;

namespace PortableThemes;

internal static class ThemeJsonSafety
{
    internal static bool IsParticle(string type, string renderer) =>
        type.Equals("Particles", StringComparison.OrdinalIgnoreCase) &&
        (renderer.Equals("Flame", StringComparison.OrdinalIgnoreCase) ||
         renderer.Equals("GlowDot", StringComparison.OrdinalIgnoreCase));

    internal static bool IsBackground(string type, string renderer) =>
        type.Equals("Background", StringComparison.OrdinalIgnoreCase) &&
        (renderer.Equals("Smoke", StringComparison.OrdinalIgnoreCase) ||
         renderer.Equals("Aurora", StringComparison.OrdinalIgnoreCase) ||
         renderer.Equals("Ember", StringComparison.OrdinalIgnoreCase) ||
         renderer.Equals("DeepCurrent", StringComparison.OrdinalIgnoreCase) ||
         renderer.Equals("Gradient", StringComparison.OrdinalIgnoreCase));

    internal static void ValidateNumericBounds(JsonElement value, string? propertyName = null)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                    ValidateNumericBounds(property.Value, property.Name);
                break;
            case JsonValueKind.Array:
                foreach (var child in value.EnumerateArray()) ValidateNumericBounds(child);
                break;
            case JsonValueKind.Number:
                if (propertyName is "Seed" or "GlassStarGeneratedSeed")
                {
                    if (!value.TryGetInt32(out _)) throw new InvalidDataException("Invalid theme seed.");
                }
                else if (!value.TryGetDouble(out double number) || !double.IsFinite(number) ||
                         Math.Abs(number) > 1_000_000)
                    throw new InvalidDataException("Theme contains an unsafe numeric value.");
                break;
        }
    }
}
