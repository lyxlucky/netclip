using Avalonia;
using Avalonia.Markup.Xaml;

namespace NetClip.Tests.Ui;

public partial class HeadlessTestApp : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
