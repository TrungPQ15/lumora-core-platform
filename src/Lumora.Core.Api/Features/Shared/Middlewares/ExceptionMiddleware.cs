using System.Net;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Lumora.Core.Api.Contracts;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Api.Middlewares;

public sealed class ExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    private async Task HandleException(
      HttpContext context,
      string code,
      string message,
      HttpStatusCode httpStatusCode)
    {
        if (context.Response.HasStarted)
        {
            LogRequestIssue(
              context,
              LogLevel.Warning,
              exception: null,
              "WriteErrorResponse",
              "The response has already started.",
              (HttpStatusCode)context.Response.StatusCode);
            return;
        }

        context.Response.StatusCode = (int)httpStatusCode;
        await context.Response.WriteAsJsonAsync(new ErrorResponse(code, message));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException)
          when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnects are expected and do not need a per-request log.
        }
        catch (OperationCanceledException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Warning,
              ex,
              "HandleRequest",
              "An operation was canceled before the request completed.",
              HttpStatusCode.RequestTimeout);

            await HandleException(
              context,
              ErrorCode.REQUEST_CANCELED,
              "The operation was canceled.",
              HttpStatusCode.RequestTimeout);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Warning,
              ex,
              "UpdateDatabase",
              "A database concurrency conflict occurred.",
              HttpStatusCode.Conflict);

            await HandleException(
              context,
              ErrorCode.CONCURRENCY_CONFLICT,
              "The resource was changed by another request. Please reload and try again.",
              HttpStatusCode.Conflict);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx)
        {
            var (code, message, statusCode) = pgEx.SqlState switch
            {
                "23505" => (
                  ErrorCode.DUPLICATE_RESOURCE,
                  "A resource with the same unique value already exists.",
                  HttpStatusCode.Conflict),
                "23503" => (
                  ErrorCode.DATABASE_ERROR,
                  "The resource is referenced by another resource.",
                  HttpStatusCode.Conflict),
                "23502" or "23514" => (
                  ErrorCode.BAD_REQUEST,
                  "The submitted data violates a database constraint.",
                  HttpStatusCode.BadRequest),
                _ => (
                  ErrorCode.DATABASE_ERROR,
                  "The database operation could not be completed.",
                  HttpStatusCode.InternalServerError)
            };

            LogRequestIssue(
              context,
              LogLevel.Error,
              ex,
              "UpdateDatabase",
              "A PostgreSQL update failed.",
              statusCode,
              pgEx.SqlState,
              pgEx.ConstraintName);
            await HandleException(context, code, message, statusCode);
        }
        catch (DbUpdateException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Error,
              ex,
              "UpdateDatabase",
              "A database update failed.",
              HttpStatusCode.InternalServerError);

            await HandleException(
              context,
              ErrorCode.DATABASE_ERROR,
              "The database operation could not be completed.",
              HttpStatusCode.InternalServerError);
        }
        catch (JsonException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Warning,
              ex,
              "ValidateRequest",
              "The request body was invalid JSON.",
              HttpStatusCode.BadRequest);

            await HandleException(
              context,
              ErrorCode.BAD_REQUEST,
              "The request body contains invalid JSON.",
              HttpStatusCode.BadRequest);
        }
        catch (ArgumentException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Warning,
              ex,
              "ValidateRequest",
              "The request contained an invalid argument.",
              HttpStatusCode.BadRequest);

            await HandleException(
              context,
              ErrorCode.BAD_REQUEST,
              "The request contains an invalid argument.",
              HttpStatusCode.BadRequest);
        }
        catch (FormatException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Warning,
              ex,
              "ValidateRequest",
              "The request contained an invalid format.",
              HttpStatusCode.BadRequest);

            await HandleException(
              context,
              ErrorCode.BAD_REQUEST,
              "The request contains a value with an invalid format.",
              HttpStatusCode.BadRequest);
        }
        catch (TimeoutException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Error,
              ex,
              "HandleRequest",
              "The request timed out.",
              HttpStatusCode.GatewayTimeout);

            await HandleException(
              context,
              ErrorCode.REQUEST_TIMEOUT,
              "The operation timed out.",
              HttpStatusCode.GatewayTimeout);
        }
        catch (NpgsqlException ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Error,
              ex,
              "AccessDatabase",
              "A PostgreSQL operation failed.",
              HttpStatusCode.ServiceUnavailable);

            await HandleException(
              context,
              ErrorCode.DATABASE_ERROR,
              "The database is temporarily unavailable.",
              HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception ex)
        {
            LogRequestIssue(
              context,
              LogLevel.Error,
              ex,
              "HandleRequest",
              "An unhandled exception occurred.",
              HttpStatusCode.InternalServerError);

            await HandleException(
              context,
              ErrorCode.INTERNAL_SERVER_ERROR,
              "An unexpected error occurred.",
              HttpStatusCode.InternalServerError);
        }
    }

    private void LogRequestIssue(
      HttpContext context,
      LogLevel level,
      Exception? exception,
      string operation,
      string errorMessage,
      HttpStatusCode statusCode,
      string? sqlState = null,
      string? constraint = null)
    {
        _logger.Log(
          level,
          exception,
          "Operation {Operation} failed in {Component}. TraceId={TraceId}, Path={Path}, Method={Method}, StatusCode={StatusCode}, ErrorType={ErrorType}, ErrorMessage={ErrorMessage}, SqlState={SqlState}, Constraint={Constraint}",
          operation,
          nameof(ExceptionMiddleware),
          Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier,
          context.Request.Path.Value,
          context.Request.Method,
          (int)statusCode,
          exception?.GetType().Name ?? "ResponseAlreadyStarted",
          errorMessage,
          sqlState,
          constraint);
    }
}