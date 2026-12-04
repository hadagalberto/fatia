namespace Fatia.Hybrid;

/// <summary>A document identifier and a finite score.</summary>
public readonly record struct ScoredDocument(string Id, double Score);
