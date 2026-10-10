namespace Glossa.Core.Llm;

/// <summary>The model the wizard recommends, and why; null profile - none fits, only the dictionaries or one's own API.</summary>
public sealed record ModelAdvice(string? Profile, string Reason)
{
    // A card's total as the driver reports it is a little under its nominal size (16 GB - 16 376 MB): the steps sit below it.
    private const long Whole26b = 15 * 1024, Whole12b = 15 * 512, Light = 7 * 512;

    /// <summary>
    /// "По вместимости" (the user, 2026-10-04): the model that fits the video memory whole - 26B from 16 GB, 12B from 8 GB
    /// (the same quality, 93-94%), E4B from 4 GB (75%); below that, or no card, the dictionaries or one's own API.
    /// </summary>
    /// <param name="vramTotalMb">The card's video memory; -1 when it could not be read.</param>
    public static ModelAdvice Recommend(long vramTotalMb) => vramTotalMb switch
    {
        >= Whole26b => new("gemma26b", "видеокарта от 16 ГБ - самая сильная модель помещается целиком"),
        >= Whole12b => new("gemma12b", "видеокарта от 8 ГБ - модель того же качества, что 26B, помещается целиком"),
        >= Light => new("light", "видеокарта от 4 ГБ - лёгкая модель, переводит проще"),
        < 0 => new(null, "видеопамять не определилась - если знаешь свою видеокарту, выбери модель сам, иначе начни со словарей"),
        _ => new(null, "видеопамяти меньше 4 ГБ - модели не поместятся, хватит словарей или своего API"),
    };
}
