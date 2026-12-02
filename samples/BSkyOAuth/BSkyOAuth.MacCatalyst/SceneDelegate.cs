// <copyright file="SceneDelegate.cs" company="Drastic Actions">
// Copyright (c) Drastic Actions. All rights reserved.
// </copyright>

namespace BSkyOAuth;

/// <summary>
/// Scene Delegate.
/// </summary>
[Register("SceneDelegate")]
public class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    /// <summary>
    /// Gets or sets the scene's window.
    /// </summary>
    [Export("window")]
    public UIWindow? Window { get; set; }

    /// <inheritdoc/>
    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (scene is not UIWindowScene windowScene)
        {
            return;
        }

        this.Window = new UIWindow(windowScene)
        {
            RootViewController = new LoginViewController(),
        };
        this.Window.MakeKeyAndVisible();
    }
}
