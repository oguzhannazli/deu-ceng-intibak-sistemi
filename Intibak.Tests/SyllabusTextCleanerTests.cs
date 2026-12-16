using Intibak.Core.Services;

namespace Intibak.Tests;

public class SyllabusTextCleanerTests
{
    [Fact]
    public void CleanWeeklyTopics_RemovesPureExamsAndQuizzes_WhilePreservingRealTopics()
    {
        var rawTopics = new[]
        {
            "W1: Function and its types",
            "W7: Mid-term exam",
            "W8: Amasya Protocol, National Pact, Mid-Term.",
            "W9: Midterm Exam Studying Course Note",
            "W10: Quiz 2",
            "W12: Binary Search Trees and AVL Trees",
            "W15: Midterm exam is done between 7th and 15th weeks.",
            "W16: Final exam 17 Final Exam",
            "W16: Final Sınavı"
        };

        var cleaned = SyllabusTextCleaner.CleanWeeklyTopics(rawTopics);

        Assert.Equal(3, cleaned.Count);
        Assert.Equal("Function and its types", cleaned[0]);
        Assert.Equal("Amasya Protocol, National Pact", cleaned[1]);
        Assert.Equal("Binary Search Trees and AVL Trees", cleaned[2]);
    }

    [Fact]
    public void BuildAiComparisonText_ExcludesObjectivesWhenContentExists_AndFallsBackWhenEmpty()
    {
        var (textWithContent, usedFallback1) = SyllabusTextCleaner.BuildAiComparisonText(
            title: "Data Structures",
            syllabusContent: "Hash tables, trees, graphs",
            weeklyTopics: ["W1: Recursion", "W7: Midterm Exam", "W14: Red-Black Trees"],
            objectives: "The aim of this course is to teach basic knowledge.");

        Assert.False(usedFallback1);
        Assert.Contains("Hash tables, trees, graphs", textWithContent);
        Assert.Contains("Red-Black Trees", textWithContent);
        Assert.DoesNotContain("Midterm Exam", textWithContent);
        Assert.DoesNotContain("The aim of this course", textWithContent);

        // İçerik boşsa objectives yedek (fallback) olarak devreye girmeli
        var (textFallback, usedFallback2) = SyllabusTextCleaner.BuildAiComparisonText(
            title: "Elective Seminar",
            syllabusContent: "",
            weeklyTopics: ["W7: Midterm Exam", "W16: Final Exam"],
            objectives: "Students will learn seminar presentation methods.");

        Assert.True(usedFallback2);
        Assert.Contains("Students will learn seminar presentation methods.", textFallback);
    }
}
