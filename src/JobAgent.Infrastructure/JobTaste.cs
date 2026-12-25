using Microsoft.ML;

namespace JobAgent.Infrastructure;

/// <summary>
/// Learns which jobs the user likes from the ones they saved, applied for or hid, with a small ML.NET text model that is
/// trained and used only on this computer. It is used only when it predicts choices it has not seen clearly better than chance.
/// </summary>
public static class JobTaste
{
    public const int MinEach = 10;
    public const double MinQuality = 0.65;
    private const int Folds = 5;

    private sealed class Example
    {
        public string Text { get; set; } = "";
        public bool Label { get; set; }
    }
    private sealed class Guess
    {
        public float Probability { get; set; }
    }

    public static string TextOf(string title, string description) =>
        $"{title}. {title}. {description[..Math.Min(description.Length, 3000)]}";

    /// <returns>A function from job text to the chance that the user likes it, or null, and how good the model is.</returns>
    public static (Func<string, float>? Predict, double? Quality) Learn(IReadOnlyList<string> liked, IReadOnlyList<string> hidden)
    {
        if (liked.Count < MinEach || hidden.Count < MinEach) return (null, null);
        var all = liked.Select((t, i) => (Text: t, Label: true, Fold: i % Folds))
            .Concat(hidden.Select((t, i) => (Text: t, Label: false, Fold: i % Folds))).ToList();

        // Every example is judged by a model that was trained without it.
        List<float> good = [], bad = [];
        for (var fold = 0; fold < Folds; fold++)
        {
            var predict = Train(all.Where(e => e.Fold != fold).Select(e => (e.Text, e.Label)));
            foreach (var e in all.Where(e => e.Fold == fold)) (e.Label ? good : bad).Add(predict(e.Text));
        }
        var quality = good.Average(g => bad.Average(b => g > b ? 1.0 : g == b ? 0.5 : 0.0));
        return (quality >= MinQuality ? Train(all.Select(e => (e.Text, e.Label))) : null, quality);
    }

    private static Func<string, float> Train(IEnumerable<(string Text, bool Label)> examples)
    {
        var ml = new MLContext(seed: 1);
        var data = ml.Data.LoadFromEnumerable(examples.Select(e => new Example { Text = e.Text, Label = e.Label }).ToList());
        var model = ml.Transforms.Text.FeaturizeText("Features", nameof(Example.Text))
            .Append(ml.BinaryClassification.Trainers.LbfgsLogisticRegression()).Fit(data);
        var engine = ml.Model.CreatePredictionEngine<Example, Guess>(model);
        return text => engine.Predict(new Example { Text = text }).Probability;
    }
}
