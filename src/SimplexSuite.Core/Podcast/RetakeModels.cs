using System.Security.Cryptography;
using SimplexSuite.Core.Common;

namespace SimplexSuite.Core.Podcast;

public sealed record RetakeModel(string Id, string Name, string? File = null, string? Sha256 = null)
{
    public string? Path => File == null ? null : System.IO.Path.Combine(AppPaths.ModelsDir, "retake-" + File);
    public bool IsInstalled => Path is not { } path || System.IO.File.Exists(path);
}

public static class RetakeModels
{
    private const string Source = "https://raw.githubusercontent.com/richardpl/arnndn-models/0fda24c46d78f0207d820bb970fbe85c1971b39c/";
    public static readonly IReadOnlyList<RetakeModel> All = new[]
    {
        new RetakeModel("none", "Pegelabgleich ohne Rauschmodell"),
        new RetakeModel("standard", "RNNoise · Standard", "std.rnnn", "6b8943dc4a9b6b24425873992a44f29c0577503276456af46a8854774faeb294"),
        new RetakeModel("voice", "RNNoise · Studio & Stimme", "bd.rnnn", "ae3f7411e1e6a884f839a4a145c394408398f09854dbc1216ee02faafc98a17b"),
    };

    public static RetakeModel Selected => All.FirstOrDefault(m => m.Id == AppSettings.Current.RetakeDenoiseModel) ?? All[0];

    public static async Task InstallAsync(RetakeModel model, CancellationToken ct)
    {
        if (model.File == null || model.Path is not { } path) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var bytes = await http.GetByteArrayAsync(Source + model.File, ct);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Das geladene Rauschmodell stimmt nicht mit der Prüfsumme überein.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
