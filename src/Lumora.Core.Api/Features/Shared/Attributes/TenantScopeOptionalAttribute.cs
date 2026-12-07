namespace Lumora.Core.Api.Features.Shared.Attributes;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
public sealed class TenantScopeOptionalAttribute : Attribute
{
}