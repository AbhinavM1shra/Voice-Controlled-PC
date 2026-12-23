namespace Assistant.Voice;

/// <summary>One file of a feature.</summary>
/// <param name="Name">Its path in the folder with the models, with "/". It has the same path at the place it is downloaded from.</param>
/// <param name="Sha256">In lower case.</param>
public sealed record FeatureFile(string Name, long Bytes, string Sha256);

/// <summary>One version of a feature: a model with its files.</summary>
/// <param name="Id">As it is saved, and its folder at the place it is downloaded from.</param>
/// <param name="Feature">What the user knows it as.</param>
/// <param name="Name">The model and its size.</param>
/// <param name="Files">All of them.</param>
public sealed record FeatureVersion(string Id, Part Part, string Feature, string Name, Needs Needs, IReadOnlyList<FeatureFile> Files)
{
    public long Bytes => Files.Sum(f => f.Bytes);
}

/// <summary>
/// The features with models of their own, their versions, and what each needs. The best version of a feature comes first. The speech
/// model is VoicePc's own <c>ModelCatalog</c>, which a test compares with this one. The other sizes and hashes are those of the files that the
/// app was developed with (24 Dec 2026).
/// </summary>
public static class FeatureList
{
    public static FeatureVersion Talking { get; } = new("parakeet-v2-int8", Part.Talking, "Talking and typing", "Parakeet v2 int8", new(MemoryGb: 8, FreeGb: 2),
        [
            new("sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/encoder.int8.onnx", 652282309, "92a10bd9c23936ea0566c29f963bc57c2a5df4261b6a8921c39abea66557ca8b"),
            new("sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/decoder.int8.onnx", 7257753, "4d097bae3bac5c96018d5293ba39f1b657296102b142affda40378f38b020f41"),
            new("sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/joiner.int8.onnx", 1739080, "77a29f3e5ac7d37074e0af465391b80f314015d5b97f0f90c6c7767f1d56f428"),
            new("sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/tokens.txt", 9384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
            new("silero_vad.onnx", 2204103, "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31"),
        ]);

    public static FeatureVersion LongerRequests { get; } = new("qwen3-4b-int8", Part.LongerRequests, "Longer requests", "Qwen3-4B int8", new(MemoryGb: 32, FreeGb: 10, IntelGraphics: true),
        [
            new("OpenVINO/Qwen3-4B-int8-ov/added_tokens.json", 707, "c0284b582e14987fbd3d5a2cb2bd139084371ed9acbae488829a1c900833c680"),
            new("OpenVINO/Qwen3-4B-int8-ov/chat_template.jinja", 4168, "a55ee1b1660128b7098723e0abcd92caa0788061051c62d51cbe87d9cf1974d8"),
            new("OpenVINO/Qwen3-4B-int8-ov/config.json", 1535, "8de935ea1cdb814c2795b8ca82764009cc2f0cfbe28af8e46559d371ece31cfe"),
            new("OpenVINO/Qwen3-4B-int8-ov/generation_config.json", 214, "64d86df2173901c58389974bde21f7d2ab9eb7d79f35a337753329d39cf265c0"),
            new("OpenVINO/Qwen3-4B-int8-ov/graph.pbtxt", 1238, "b1e719ef27f589050ae2aa00b1340750c203af0e844f0ecc12771b21a6e2b366"),
            new("OpenVINO/Qwen3-4B-int8-ov/merges.txt", 1671853, "8831e4f1a044471340f7c0a83d7bd71306a5b867e95fd870f74d0c5308a904d5"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_config.json", 520, "322d07b32a8ad646bd7e241e9317a0eaabfa69e0a4fcde0c715ca093212b07c8"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_detokenizer.bin", 2189717, "d73093f72c80ebcaffb76a192727170ecd3c6a06c4df52df0e76b3f70ad9d7f7"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_detokenizer.xml", 11650, "f8acc3984a6c6afc7174051d41c4a369c2fe7dabc6d7aae2ceef53c7fa20496a"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_model.bin", 4026830485, "a068f823481f8da85cbb49651edc3768700752fdeac6fb8ff9d391db405e6da0"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_model.xml", 3533085, "3f6af24761fd17d8282160d486bb3614b8c7277867d46b7f596e2a1fa3e9a553"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_tokenizer.bin", 5588835, "63c613e041e2d7f84f7376d6b628b72c8af29259b4d1b27540035f0d9ef034b3"),
            new("OpenVINO/Qwen3-4B-int8-ov/openvino_tokenizer.xml", 28644, "26cfc9aab74ab653816a313af90ac04d0ec125a8042b6517f5939b7a0eb40f10"),
            new("OpenVINO/Qwen3-4B-int8-ov/special_tokens_map.json", 613, "76862e765266b85aa9459767e33cbaf13970f327a0e88d1c65846c2ddd3a1ecd"),
            new("OpenVINO/Qwen3-4B-int8-ov/tokenizer.json", 11422654, "aeb13307a71acd8fe81861d94ad54ab689df773318809eed3cbe794b4492dae4"),
            new("OpenVINO/Qwen3-4B-int8-ov/tokenizer_config.json", 5404, "443bfa629eb16387a12edbf92a76f6a6f10b2af3b53d87ba1550adfcf45f7fa0"),
            new("OpenVINO/Qwen3-4B-int8-ov/vocab.json", 2776833, "ca10d7e9fb3ed18575dd1e277a2579c16d108e32f27439684afa0e10b1440910"),
        ]);

    public static FeatureVersion LongerRequestsSmaller { get; } = new("qwen3-4b-int4", Part.LongerRequests, "Longer requests, smaller", "Qwen3-4B int4", new(MemoryGb: 16, FreeGb: 6, IntelGraphics: true),
        [
            new("OpenVINO/Qwen3-4B-int4-ov/added_tokens.json", 707, "c0284b582e14987fbd3d5a2cb2bd139084371ed9acbae488829a1c900833c680"),
            new("OpenVINO/Qwen3-4B-int4-ov/chat_template.jinja", 4168, "a55ee1b1660128b7098723e0abcd92caa0788061051c62d51cbe87d9cf1974d8"),
            new("OpenVINO/Qwen3-4B-int4-ov/config.json", 1535, "8de935ea1cdb814c2795b8ca82764009cc2f0cfbe28af8e46559d371ece31cfe"),
            new("OpenVINO/Qwen3-4B-int4-ov/generation_config.json", 214, "64d86df2173901c58389974bde21f7d2ab9eb7d79f35a337753329d39cf265c0"),
            new("OpenVINO/Qwen3-4B-int4-ov/graph.pbtxt", 1238, "b1e719ef27f589050ae2aa00b1340750c203af0e844f0ecc12771b21a6e2b366"),
            new("OpenVINO/Qwen3-4B-int4-ov/merges.txt", 1671853, "8831e4f1a044471340f7c0a83d7bd71306a5b867e95fd870f74d0c5308a904d5"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_config.json", 516, "35d87aee2f0eee5380820b4ab47d091a81fa6046f1eb3bd8cf7c9e952e2d7cf7"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_detokenizer.bin", 2189717, "d73093f72c80ebcaffb76a192727170ecd3c6a06c4df52df0e76b3f70ad9d7f7"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_detokenizer.xml", 11650, "f8acc3984a6c6afc7174051d41c4a369c2fe7dabc6d7aae2ceef53c7fa20496a"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_model.bin", 2263625445, "074214fa29ab1b479536fc7184ef3036e7b355a5835e8590b61b70a8de1df2f9"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_model.xml", 3433696, "b0b632ea0e6b1c934b514a1cb48b03faac2868b2cdefc3e9c46de53bde5dab44"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_tokenizer.bin", 5588835, "63c613e041e2d7f84f7376d6b628b72c8af29259b4d1b27540035f0d9ef034b3"),
            new("OpenVINO/Qwen3-4B-int4-ov/openvino_tokenizer.xml", 28644, "26cfc9aab74ab653816a313af90ac04d0ec125a8042b6517f5939b7a0eb40f10"),
            new("OpenVINO/Qwen3-4B-int4-ov/special_tokens_map.json", 613, "76862e765266b85aa9459767e33cbaf13970f327a0e88d1c65846c2ddd3a1ecd"),
            new("OpenVINO/Qwen3-4B-int4-ov/tokenizer.json", 11422654, "aeb13307a71acd8fe81861d94ad54ab689df773318809eed3cbe794b4492dae4"),
            new("OpenVINO/Qwen3-4B-int4-ov/tokenizer_config.json", 5404, "443bfa629eb16387a12edbf92a76f6a6f10b2af3b53d87ba1550adfcf45f7fa0"),
            new("OpenVINO/Qwen3-4B-int4-ov/vocab.json", 2776833, "ca10d7e9fb3ed18575dd1e277a2579c16d108e32f27439684afa0e10b1440910"),
        ]);

    public static FeatureVersion FaceAndHands { get; } = new("mediapipe", Part.FaceAndHands, "Face and hands", "MediaPipe", new(IntelGraphicsOrAiChip: true, Camera: true),
        [
            new("vision/canned_gesture_classifier.tflite", 7773, "62a87ded76da05155f6a59c8babb4c537c138c25138b29450fb030e207a5c0e9"),
            new("vision/face_blendshapes.tflite", 955312, "4f36dded049db18d76048567439b2a7f58f1daabc00d78bfe8f3ad396a2d2082"),
            new("vision/face_detector.tflite", 229746, "b4578f35940bf5a1a655214a1cce5cab13eba73c1297cd78e1a04c2380b0152f"),
            new("vision/face_landmarks_detector.tflite", 2553590, "c7d54204ce0448474c7f3fa9af494787c0965cbdd6f20fc72867e43046bd43d5"),
            new("vision/gesture_embedder.tflite", 546000, "54abe78de1d1cd5e3cdaa0dab01db18e3ec7e09a76e7c3b5fa278572f7a60977"),
            new("vision/hand_detector.tflite", 2339878, "945f713bc23570bd4ed60f848c401dc8eaf95713183d43ba14cf12e467d27a7d"),
            new("vision/hand_landmarks_detector.tflite", 5478949, "6acda74af3fbf40e68265c20c7394b2bad81a16a481dcd79ad7a081887c3d6b9"),
        ]);

    public static IReadOnlyList<FeatureVersion> All { get; } = [Talking, LongerRequests, LongerRequestsSmaller, FaceAndHands];

    public static IReadOnlyList<FeatureVersion> VersionsOf(Part part) => [.. All.Where(v => v.Part == part)];

    public static FeatureVersion? Find(string id) => All.FirstOrDefault(v => v.Id == id);
}
