namespace Potato;

internal static class Scalar
{
    // Math.Abs is a native call on the player's Mono. An expression needs a cast to float here, because Mono keeps
    // its extra precision when it inlines this.
    internal static float Abs(float x) => x < 0 ? -x : x;
}
