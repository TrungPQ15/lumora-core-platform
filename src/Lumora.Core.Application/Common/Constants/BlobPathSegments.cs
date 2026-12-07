namespace Lumora.Core.Application.Common.Constants;

public static class BlobPathSegments
{
    public const string TenantPrefix = "tenant";
    public const string AgentsSegment = "agents";
    public const string SourcesSegment = "sources";
    public const string OriginalSegment = "original";
    public const string ProcessedSegment = "processed";
    public const string OntologySegment = "ontology";
    // Files (Phase 15): tenants/{tenantId}/files/{fileId}/original|derived/{kind}/{name}
    public const string TenantsSegment = "tenants";
    public const string FilesSegment = "files";
    public const string DerivedSegment = "derived";
    // Branding images: tenants/{tenantId}/branding/logo/{imageId}.{ext} and users/{userId}/avatar/{imageId}.{ext}
    public const string BrandingSegment = "branding";
    public const string LogoSegment = "logo";
    public const string UsersSegment = "users";
    public const string AvatarSegment = "avatar";
}