namespace JobAgent.Core;

/// <summary>
/// One estimated ATS score for a tailored resume: half for the job's requirements the resume shows, where must-haves
/// count double, and half for the job's keywords in the text. Real systems each score in their own way.
/// </summary>
public record AtsScore(int Before, int After)
{
    public static AtsScore? For(ResumeDraft draft)
    {
        double total = draft.Requirements.Sum(Weight), shown = draft.Requirements.Where(r => r.Evidence is not null).Sum(Weight);
        if (total == 0 && draft.KeywordsTotal == 0) return null;
        int Score(int keywords)
        {
            var parts = new List<double>();
            if (total > 0) parts.Add(shown / total);
            if (draft.KeywordsTotal > 0) parts.Add(keywords / (double)draft.KeywordsTotal);
            return (int)Math.Round(100 * parts.Average());
        }
        return new(Score(draft.KeywordsBefore), Score(draft.KeywordsAfter));
    }

    private static int Weight(DraftRequirement r) => r.MustHave ? 2 : 1;
}
