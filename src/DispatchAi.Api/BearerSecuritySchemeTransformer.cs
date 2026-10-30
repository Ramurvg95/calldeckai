using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace DispatchAi.Api;

/// <summary>Declares the JWT bearer scheme in the OpenAPI document, so tools know how to call <c>/api/*</c>.</summary>
internal sealed class BearerSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "A JWT whose sub is a member of the business. Locally: dotnet user-jwts create --name demo-owner.",
        };
        return Task.CompletedTask;
    }
}
