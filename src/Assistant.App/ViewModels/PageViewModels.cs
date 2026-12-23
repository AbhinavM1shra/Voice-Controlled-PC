using Assistant.App.Pretend;

namespace Assistant.App.ViewModels;

/// <summary>Features: how large each part is and where it is kept.</summary>
internal sealed class FeaturesViewModel(PretendApp app)
{
    public string Talking => $"Commands and dictation. {app.TalkingSize}";

    public string LongerRequests => $"“Tell Rahul I’m running late” in one go. {app.LongerRequestsSize}";

    public string Place => $"{app.ModelsDrive}, {app.ModelsUsed} used";
}

/// <summary>Your profile: who is signed in.</summary>
internal sealed class ProfileViewModel(PretendApp app)
{
    public string Id => app.UserId;
}
