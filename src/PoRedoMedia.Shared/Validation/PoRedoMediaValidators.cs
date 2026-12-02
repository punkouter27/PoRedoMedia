using System.Diagnostics.CodeAnalysis;
using FluentValidation;
using PoRedoMedia.Shared.Models;

namespace PoRedoMedia.Shared.Validation;

/// <summary>
/// Trim- and AOT-safe callback used by both <c>PoRedoMedia.Api</c> and <c>PoRedoMedia.Client</c>
/// to register every shared FluentValidation validator from a single source of truth.
/// </summary>
public interface IValidatorRegistrar
{
    void Register<TModel, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TValidator>()
        where TValidator : class, IValidator<TModel>;
}

public static class PoRedoMediaValidators
{
    public static void RegisterAll(IValidatorRegistrar registrar)
    {
        ArgumentNullException.ThrowIfNull(registrar);
        registrar.Register<ComicRequest, ComicRequestValidator>();
        registrar.Register<MovieLessonRequest, MovieLessonRequestValidator>();
        registrar.Register<MovieUploadRequest, MovieUploadRequestValidator>();
        registrar.Register<PublishRequest, PublishRequestValidator>();
    }
}
