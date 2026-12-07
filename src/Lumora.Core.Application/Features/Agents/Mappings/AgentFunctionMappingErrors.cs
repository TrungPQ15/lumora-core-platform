using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Mappings;

public static class AgentFunctionMappingErrors
{
    public static readonly AppError UnknownFunction = new("AGENT_FUNCTION_MAPPING_UNKNOWN_FUNCTION", "The agent function does not exist.", ErrorType.NotFound);
    public static readonly AppError AgentNotUsable = new("AGENT_FUNCTION_MAPPING_AGENT_NOT_USABLE", "The agent is not ready for this function or uses the wrong interaction mode.", ErrorType.Validation);
    public static readonly AppError ModelNotAvailable = new("AGENT_FUNCTION_MAPPING_MODEL_NOT_AVAILABLE", "Choose one of the agent's enabled models.", ErrorType.Validation);
    public static readonly AppError Conflict = new("AGENT_FUNCTION_MAPPING_CONFLICT", "The mapping changed; reload it and retry.", ErrorType.Conflict);
}
