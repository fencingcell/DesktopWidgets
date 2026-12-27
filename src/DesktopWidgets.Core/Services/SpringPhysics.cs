namespace DesktopWidgets.Core.Services;

/// <summary>
/// Semi-implicit Euler damped harmonic oscillator for Apple Liquid Glass spring interactions
/// (elastic hover pull, cursor light inertia, and tactile click rebound).
/// Automatically reports equilibrium so rendering loops sleep at 0% CPU when idle.
/// </summary>
public struct DampedSpring
{
    public double Value;
    public double Velocity;
    public double Target;

    public DampedSpring(double initial)
    {
        Value = initial;
        Target = initial;
        Velocity = 0.0;
    }

    public bool IsAtRest(double epsilon = 0.0005)
        => Math.Abs(Target - Value) <= epsilon && Math.Abs(Velocity) <= epsilon * 10.0;

    public double Step(double dtSeconds, double stiffness = 240.0, double damping = 20.0)
    {
        var dt = Math.Clamp(dtSeconds, 0.001, 0.05);
        var force = (Target - Value) * stiffness;
        var dampForce = -Velocity * damping;
        Velocity += (force + dampForce) * dt;
        Value += Velocity * dt;

        if (IsAtRest())
        {
            Value = Target;
            Velocity = 0.0;
        }

        return Value;
    }

    public void SnapTo(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0.0;
    }
}
