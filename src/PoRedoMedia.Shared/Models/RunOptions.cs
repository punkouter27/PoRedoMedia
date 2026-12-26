namespace PoRedoMedia.Shared.Models;

/// <summary>The option keys a run request may carry, and their fixed values.</summary>
public static class RunOptions
{
    /// <summary>Model id from the model picker for looking at an image. Absent = the default provider.</summary>
    public const string VisionModel = "Vision.model";

    /// <summary>
    /// A description of the picture written on the user's device. When present the server does not
    /// look at the picture itself.
    /// </summary>
    public const string VisionDescription = "Vision.description";

    /// <summary>
    /// Normalized object/face bounding boxes (<see cref="VisionBoxDto"/>[]) detected on-device via Florence-2
    /// (<c>&lt;OD&gt;</c> / phrase grounding) so sticker overlays aim at real subjects.
    /// </summary>
    public const string VisionBoxes = "Vision.boxes";

    /// <summary>Optional client-previewed visual effect override (e.g. VHS, ComicHalftone, CRT).</summary>
    public const string VideoPreviewEffect = "Video.previewEffect";

    /// <summary>Id of a recipe in <see cref="StyleRecipeCatalog"/>. Absent = recreate the picture as it is.</summary>
    public const string RestyleStyle = "Restyle.style";

    /// <summary>A style in the user's own words. Wins over <see cref="RestyleStyle"/>.</summary>
    public const string RestylePrompt = "Restyle.prompt";

    public const string MemeMode = "MemeCaption.mode";
    public const string MemeModeAi = "ai";
    public const string MemeModeText = "text";
    public const string MemeTop = "MemeCaption.top";
    public const string MemeBottom = "MemeCaption.bottom";

    /// <summary>What should happen in the clip. Required for Photo to video.</summary>
    public const string VideoPrompt = "PhotoToVideo.prompt";

    /// <summary>The director's persona for Meme-ify, such as "Brainrot". Absent = the default.</summary>
    public const string VideoPersona = "Memeify.persona";

    /// <summary>"original", "9:16" or "1:1". Applies to the whole render.</summary>
    public const string VideoAspect = "Video.aspect";

    /// <summary>Seconds into the video where the result starts and ends. Absent = the whole video.</summary>
    public const string VideoTrimStart = "Video.trimStart";
    public const string VideoTrimEnd = "Video.trimEnd";

    /// <summary>The roast voice: "Comic", "Neural" or "Rap". Absent = the first one the server offers.</summary>
    public const string VideoRoastVoice = "VideoRoast.voice";

    /// <summary>
    /// "1" for brutal, profane roast jokes; "0" for sharp jokes without profanity. Absent = "1" (the default on Create).
    /// </summary>
    public const string VideoRoastCrude = "VideoRoast.crude";

    /// <summary>
    /// "1" when what is said in the video is a narrator's voice-over (a Create Movie clip): the roast answers the
    /// narrator, and its lines wait for the narrator's pauses. Absent = the speech is the video's own.
    /// </summary>
    public const string VideoRoastNarrated = "VideoRoast.narrated";

    /// <summary>
    /// The moments the picture changes most suddenly (a fall, a crash), as milliseconds separated by commas, measured
    /// from the film itself (a Create Movie clip). Cues snap to them first: the clip's loudness also carries the
    /// narrator, whose words are not the action. Absent = cues snap to loud hits only.
    /// </summary>
    public const string VideoImpacts = "Video.impacts";

    /// <summary>
    /// "1" when the video's own sound carries a narrator who must stay on top (a Create Movie clip): the source plays at
    /// full level and the meme sounds come in lower. Absent = the usual mix, where the meme sounds cut through.
    /// </summary>
    public const string VideoVoiceFirst = "Video.voiceFirst";

    /// <summary>"1" when the video stars a child to be called "it" (a Kids' movie clip): meme text uses no gendered word for it.</summary>
    public const string VideoChildIsIt = "Video.childIsIt";

    /// <summary>
    /// The <see cref="MemeMix"/> as five digits: roast meanness, swearing and lines, meme sounds and pictures. Absent = the
    /// mix <see cref="VideoRoastCrude"/> stands for.
    /// </summary>
    public const string VideoMix = "Video.mix";

    /// <summary>One style prompt for Bulk styles, index 0 to 9. None sent = the user's saved set.</summary>
    public static string BulkPrompt(int index) => $"BulkStyles.prompt{index}";

    /// <summary>How hard the Rap roast hits ("Gentle", "Roast", "Scorched", "Nuclear"). Absent = Nuclear.</summary>
    public const string RoastIntensity = "RapRoast.intensity";

    /// <summary>"1" to allow explicit language in Rap roast, "0" to keep it clean. Absent = "1".</summary>
    public const string RoastExplicit = "RapRoast.explicit";

    /// <summary>Delivery style for Rap roast: "standup" or "rap". Absent = "standup".</summary>
    public const string RoastStyle = "RapRoast.style";

    /// <summary>User-supplied inside jokes, names, and topical angles for video roasts and the director.</summary>
    public const string VideoRoastContext = "VideoRoast.context";

    /// <summary>Earlier movie clips' best roast lines (" || "-separated) for movie-wide running gags and callbacks.</summary>
    public const string VideoRoastCallbacks = "VideoRoast.callbacks";

    /// <summary>"1" to TV-bleep profanity with a 1 kHz tone and [BLEEP] display text.</summary>
    public const string VideoBleep = "Video.bleep";
}

/// <summary>Normalized (0..1) bounding box detected on-device by Florence-2 for sticker aiming.</summary>
public sealed record VisionBoxDto(string Label, double X, double Y, double W, double H)
{
    public double CenterX => Math.Clamp(X + W / 2.0, 0.0, 1.0);
    public double CenterY => Math.Clamp(Y + H / 2.0, 0.0, 1.0);
}
