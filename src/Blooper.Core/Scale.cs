namespace Blooper.Core;

public sealed record Scale(string Tonic, string Mode)
{
    public override string ToString() => $"{Tonic} {Mode}";
}

public sealed record ScaleCandidate(Scale Scale, double Fitness);
