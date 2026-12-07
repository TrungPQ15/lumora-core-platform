using System.Text.Json.Serialization;

namespace Lumora.Core.Api.Contracts;

public sealed record ErrorResponse(
  string Code,
  string Message,
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  IReadOnlyDictionary<string, string[]>? Errors = null,
  // The numbers and names the message mentions, for clients that word the error from its code.
  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  IReadOnlyDictionary<string, string>? Values = null);
