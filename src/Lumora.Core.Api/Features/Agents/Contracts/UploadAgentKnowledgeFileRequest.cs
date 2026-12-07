using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace Lumora.Core.Api.Features.Agents.Contracts;

public sealed class UploadAgentKnowledgeFileRequest
{
    [Required]
    public IFormFile? File { get; init; }

    public string? ChecksumSha256 { get; init; }
}