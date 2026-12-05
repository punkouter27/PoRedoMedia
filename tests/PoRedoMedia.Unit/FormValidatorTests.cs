using PoRedoMedia.Shared.Models;
using PoRedoMedia.Shared.Validation;

namespace PoRedoMedia.UnitTests;

/// <summary>The form rules the pages check before sending and the API checks again (Shared/Validation).</summary>
public sealed class FormValidatorTests
{
    [Fact]
    public void Comic_and_movie_forms_check_their_lines_films_and_the_servers_limits()
    {
        // A comic needs a conversation of a couple of lines and not too much.
        {
            var rules = new ComicRequestValidator();

            Assert.True(rules.Validate(new ComicRequest("Maya: did you eat my leftovers\nSam: define eat")).IsValid);
            var tooShort = rules.Validate(new ComicRequest("  \r\n hi \r\n "));
            Assert.Equal(nameof(ComicRequest.Conversation), Assert.Single(tooShort.Errors).PropertyName);
            Assert.False(rules.Validate(new ComicRequest(new string('a', ComicRequest.MaxLength + 1))).IsValid);
        }

        // A movie needs films within the servers limits.
        {
            var rules = new MovieLessonRequestValidator();
            var limits = new MovieLimits(MaxFilms: 2, MaxTopicLength: 10);
            MovieLessonRequest Request(int films, string topic = "", int number = 1) =>
                new("General", "", topic, "", number, [.. Enumerable.Range(0, films).Select(_ => new MovieFilmDto(Guid.NewGuid(), "", false))]);

            Assert.True(rules.Validate(Request(1), limits).IsValid);
            Assert.Equal("Add a film first.", Assert.Single(rules.Validate(Request(0), limits).Errors).ErrorMessage);
            Assert.Contains("Remove 1", Assert.Single(rules.Validate(Request(3), limits).Errors).ErrorMessage);
            Assert.Equal(nameof(MovieLessonRequest.Topic), Assert.Single(rules.Validate(Request(1, topic: "far too long a topic"), limits).Errors).PropertyName);
            Assert.Equal(nameof(MovieLessonRequest.Number), Assert.Single(rules.Validate(Request(1, number: 0), limits).Errors).PropertyName);
        }

        // A movie check without the servers limits says what is missing.
        {
            var rules = new MovieLessonRequestValidator();

            var missing = Assert.Throws<InvalidOperationException>(() =>
                rules.Validate(new MovieLessonRequest("General", "", "", "", 1, [new MovieFilmDto(Guid.NewGuid(), "", false)])));
            Assert.Contains(nameof(MovieLimits), missing.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Upload_and_publishing_forms_check_their_fields_and_every_rule_is_registered()
    {
        // The api and the client register every form rule by type.
        {
            foreach (var source in new[] { "src/PoRedoMedia.Api/Program.cs", "src/PoRedoMedia.Client/Program.cs" })
            {
                var text = File.ReadAllText(Path.Combine(RepoRoot(), source));
                Assert.Contains("PoRedoMediaValidators.RegisterAll(", text, StringComparison.Ordinal);
                Assert.DoesNotContain("AddValidatorsFrom", text, StringComparison.Ordinal);
            }

            var recorded = new RecordingValidatorRegistrar();
            PoRedoMediaValidators.RegisterAll(recorded);
            Assert.Equal(
                [
                    (typeof(ComicRequest), typeof(ComicRequestValidator)),
                    (typeof(MovieLessonRequest), typeof(MovieLessonRequestValidator)),
                    (typeof(MovieUploadRequest), typeof(MovieUploadRequestValidator)),
                    (typeof(PublishRequest), typeof(PublishRequestValidator)),
                ],
                recorded.Registrations);
        }

        // An upload needs a title a known privacy and a time still to come.
        {
            var rules = new MovieUploadRequestValidator();

            Assert.True(rules.Validate(new MovieUploadRequest("Treehouse Day", "", "", "Private", null)).IsValid);
            var wrong = rules.Validate(new MovieUploadRequest(" ", "", "", "Everyone", DateTimeOffset.UtcNow.AddDays(-1)));
            Assert.Equal(
                [nameof(MovieUploadRequest.Title), nameof(MovieUploadRequest.Privacy), nameof(MovieUploadRequest.PublishAt)],
                wrong.Errors.Select(e => e.PropertyName));
        }

        // A replace or delete needs a link to a youtube video and a delete needs nothing else.
        {
            var rules = new MovieUploadRequestValidator();

            Assert.True(rules.Validate(new MovieUploadRequest("Treehouse Day", "", "", "Private", null, "https://youtu.be/dQw4w9WgXcQ")).IsValid);
            Assert.True(rules.Validate(new MovieUploadRequest("", "", "", "", null, "https://youtu.be/dQw4w9WgXcQ", DeleteOnly: true)).IsValid);
            Assert.Equal([nameof(MovieUploadRequest.Replace)],
                rules.Validate(new MovieUploadRequest("Treehouse Day", "", "", "Private", null, "https://www.youtube.com/@channel")).Errors.Select(e => e.PropertyName));
            Assert.Equal([nameof(MovieUploadRequest.Replace)],
                rules.Validate(new MovieUploadRequest("", "", "", "", null, null, DeleteOnly: true)).Errors.Select(e => e.PropertyName));
        }
    }

    private sealed class RecordingValidatorRegistrar : IValidatorRegistrar
    {
        public List<(Type Model, Type Validator)> Registrations { get; } = [];

        public void Register<TModel, TValidator>()
            where TValidator : class, FluentValidation.IValidator<TModel> =>
            Registrations.Add((typeof(TModel), typeof(TValidator)));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PoRedoMedia.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("PoRedoMedia.slnx not found above the test output.");
    }
}
