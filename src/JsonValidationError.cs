namespace Delightful.StoryTest;

/// <summary>
/// Describes a syntax error found in a mod JSON file by
/// <see cref="ServerOptions.FindJsonErrors"/> or
/// <see cref="ServerOptions.ValidateJsonFiles"/>.
/// </summary>
public readonly record struct JsonValidationError(string FilePath,
                                                  string Message);
