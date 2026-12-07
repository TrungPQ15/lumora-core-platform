using Microsoft.AspNetCore.Mvc;
using Lumora.Core.Api.Contracts;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Api.Extensions;

public static class ResultExtensions
{

    private static ActionResult MapError(ControllerBase controller, AppError error)
    {
        var response = new ErrorResponse(error.Code, error.Message, Values: error.Values);

        return error.Type switch
        {
            ErrorType.NotFound => controller.NotFound(response),
            ErrorType.Validation => controller.BadRequest(response),
            ErrorType.Conflict => controller.Conflict(response),
            ErrorType.Unauthorized => controller.Unauthorized(response),
            ErrorType.Forbidden => controller.StatusCode(StatusCodes.Status403Forbidden, response),
            ErrorType.TooManyRequests => controller.StatusCode(StatusCodes.Status429TooManyRequests, response),
            _ => controller.StatusCode(StatusCodes.Status500InternalServerError, response)
        };
    }

    /// <summary>403 when an endpoint about the current tenant is called without one.</summary>
    public static ObjectResult ForbiddenTenantError(this ControllerBase controller) =>
        controller.StatusCode(StatusCodes.Status403Forbidden, new ErrorResponse(
          ErrorCode.FORBIDDEN,
          "An active tenant context is required."));

    public static UnauthorizedObjectResult UnauthorizedError(this ControllerBase controller)
    {
        return controller.Unauthorized(new ErrorResponse(
          ErrorCode.UNAUTHORIZED,
          "Authentication is required."));
    }

    public static NotFoundObjectResult NotFoundError(
      this ControllerBase controller,
      string message = "The requested resource was not found.")
    {
        return controller.NotFound(new ErrorResponse(
          ErrorCode.ID_NOT_FOUND,
          message));
    }

    public static BadRequestObjectResult BadRequestError(
      this ControllerBase controller,
      string message)
    {
        return controller.BadRequest(new ErrorResponse(
          ErrorCode.BAD_REQUEST,
          message));
    }

    public static IActionResult ToErrorResult(this ControllerBase controller, AppError error)
    {
        return MapError(controller, error);
    }

    public static ActionResult<T> ToErrorResult<T>(this ControllerBase controller, AppError error)
    {
        return MapError(controller, error);
    }
}