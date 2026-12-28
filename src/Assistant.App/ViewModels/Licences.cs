namespace Assistant.App.ViewModels;

/// <summary>Something in the app that others have made.</summary>
/// <param name="What">What it does here.</param>
/// <param name="By">Whose it is, as their licence asks for it.</param>
/// <param name="Licence">The licence's name: one of <see cref="Licences.Texts"/>.</param>
internal sealed record MadeBy(string Name, string What, string By, string Licence)
{
    public string Help => $"{What}. {By}";
}

/// <summary>A licence, whole.</summary>
internal sealed record LicenceText(string Name, string Text);

/// <summary>
/// The models and libraries that the app comes with. A test compares this with the packages the projects use, so that a new one
/// is not forgotten.
/// </summary>
internal static class Licences
{
    private const string Mit = "MIT", Apache = "Apache 2.0", Ofl = "OFL 1.1", CreativeCommons = "CC BY 4.0", NvidiaOpen = "NVIDIA Open Model License";

    public static IReadOnlyList<MadeBy> Models { get; } =
    [
        new("Parakeet TDT 0.6B v2", "Speech recognition", "NVIDIA. Made smaller by the k2-fsa project", CreativeCommons),
        new("Parakeet Unified English 0.6B", "Speech recognition", "NVIDIA. Made smaller by the k2-fsa project", NvidiaOpen),
        new("Silero VAD", "Hears when somebody speaks", "Copyright (c) 2020-present Silero Team", Mit),
        new("Qwen3 4B", "Longer requests", "Alibaba Cloud. Made smaller by Intel", Apache),
        new("MediaPipe", "Face and hand tracking", "Copyright The MediaPipe Authors, Google", Apache),
    ];

    public static IReadOnlyList<MadeBy> Libraries { get; } =
    [
        new("sherpa-onnx", "Runs the speech model", "Copyright 2019-2023 Xiaomi Corporation", Apache),
        new("ONNX Runtime", "Runs the speech model", "Copyright (c) Microsoft Corporation", Mit),
        new("OpenVINO", "Runs the camera’s models", "Copyright (C) Intel Corporation", Apache),
        new("OpenVINO.CSharp.API", "Runs the camera’s models", "Guojin Yan", Apache),
        new("OpenVINO Model Server", "Runs the language model", "Copyright (C) Intel Corporation", Apache),
        new("NAudio", "Reads the microphone", "© Mark Heath 2026", Mit),
        new("FlaUI", "Finds buttons in other apps", "Copyright (c) 2016-2024 Roemer", Mit),
        new("YamlDotNet", "Reads settings", "Copyright (c) Antoine Aubry and contributors", Mit),
        new("Velopack", "Installs and updates the app", "Copyright (c) Velopack Ltd", Mit),
        new(".NET and WPF", "The app’s windows", "Copyright (c) .NET Foundation and Contributors", Mit),
        new("C#/Win32", "Asks Windows for things", "Copyright (c) Microsoft Corporation", Mit),
        new("Material Symbols", "Icons", "Google", Apache),
        new("Figtree", "Letters", "Copyright 2022 The Figtree Project Authors", Ofl),
        new("Roboto Mono", "Letters", "Copyright 2015 The Roboto Mono Project Authors", Ofl),
    ];

    /// <summary>The words of each licence, from the files in the folder Licences.</summary>
    public static IReadOnlyList<LicenceText> Texts { get; } = [Read(CreativeCommons, "CC-BY-4.0"), Read(Mit, "MIT"), Read(Ofl, "OFL-1.1"), Read(Apache, "Apache-2.0"), Read(NvidiaOpen, "NVIDIA-Open-Model")];

    private static LicenceText Read(string name, string file)
    {
        using var stream = typeof(Licences).Assembly.GetManifestResourceStream($"Assistant.App.Licences.{file}.txt")!;
        using var reader = new StreamReader(stream);
        return new LicenceText(name, reader.ReadToEnd().Trim());
    }
}
