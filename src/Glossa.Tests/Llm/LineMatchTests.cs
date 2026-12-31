using Glossa.Core.Lookup;

namespace Glossa.Tests.Llm;

/// <summary>Where the word's translation is underlined in the translated line; the lines are saved answers of the local models.</summary>
public sealed class LineMatchTests
{
    [Theory]
    [InlineData("сливаться, объединяться", "Слаймы всё больше и больше сливаются воедино!", "сливаются")]
    [InlineData("передумать", "Если бы я тренировался усерднее, она бы передумала.", "передумала")]
    [InlineData("уголовное дело", "Итак, расскажи мне подробнее об этом уголовном деле.", "уголовном деле")]
    [InlineData("обратный отсчёт", "Кольцо служит индикатором обратного отсчета.", "обратного отсчета")]
    [InlineData("пошёл нахуй", "Пошёл ты нахуй, кусок дерьма.", "Пошёл ты нахуй")]
    [InlineData("козёл", "Не будь козлом, чувак.", "козлом")]
    [InlineData("член", "Её рука скользнула вниз, к его члену.", "члену")]
    [InlineData("я", "Сегодня я, блядь, не хочу работать.", "я")]
    public void Found_in_another_form(string translation, string line, string expected)
    {
        var (start, length) = Assert.NotNull(LineMatch.Find(translation, line));
        Assert.Equal(expected, line.Substring(start, length));
    }

    [Theory]
    [InlineData("передумать", "Она бы пересмотрела свое решение.")]
    [InlineData("Черт возьми, да!", "Ебать, да! Мы победили!")]
    [InlineData("испачканный в дерьме", "Он смотрит на свою заляпанную дерьмом Ликру(TM).")]
    [InlineData("раз", "Разные обычаи.")]
    [InlineData("слово", "")]
    [InlineData(null, "Строка.")]
    public void No_guess_when_worded_differently(string? translation, string line) => Assert.Null(LineMatch.Find(translation, line));
}
