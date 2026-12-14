using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using VirtualPaper.UIOperationTest.Infrastructure;
using static VirtualPaper.UIOperationTest.Infrastructure.UiTestContext;

namespace VirtualPaper.UIOperationTest.Cases;

internal static class PageBackNavigationTests {
    public static async Task VerifyAsync(UiTestContext context) {
        var host = await context.OpenAsync<LocalizationTestPage>(new());
        var outer = new BackNavigationTestPage();
        var originalParameter = new object();
        host.TestSurface.Child = outer;
        try {
            await context.WaitAsync(() => outer.IsLoaded);
            Check(!outer.CanGoBack, "An empty page has unexpected back history");
            outer.Navigation.Navigate(typeof(LocalizationTestPage));
            outer.Navigation.Navigate(typeof(BackNavigationTestPage));
            var inner = (BackNavigationTestPage)outer.Navigation.Content;
            await context.WaitAsync(() => inner.IsLoaded);
            inner.Navigation.Navigate(typeof(LocalizationTestPage), originalParameter);
            int notifications = 0;
            outer.BackNavigationChanged += (_, _) => notifications++;
            inner.Navigation.Navigate(typeof(LocalizationTestPage), new object());
            Check(outer.CanGoBack && notifications > 0, "Nested Frame navigation did not notify its owner");

            void CancelBack(object sender, NavigatingCancelEventArgs args) => args.Cancel = args.NavigationMode == NavigationMode.Back;
            inner.Navigation.Navigating += CancelBack;
            Check(outer.TryGoBack(new SuppressNavigationTransitionInfo()) && inner.Navigation.CanGoBack
                && outer.Navigation.BackStack.Count == 1, "Cancelled inner Back escaped to the outer history");
            inner.Navigation.Navigating -= CancelBack;
            object? restoredParameter = null;
            inner.Navigation.Navigated += (_, args) => restoredParameter = args.Parameter;
            Check(outer.TryGoBack(new SuppressNavigationTransitionInfo()) && !inner.Navigation.CanGoBack
                && ReferenceEquals(outer.Navigation.Content, inner) && outer.Navigation.BackStack.Count == 1,
                "Back did not consume exactly one entry from the innermost Frame");
            Check(ReferenceEquals(restoredParameter, originalParameter),
                "Native Back did not retain its original parameter");
            Check(outer.TryGoBack(new SuppressNavigationTransitionInfo()) && !outer.CanGoBack,
                "Exhausted inner history did not fall back to the outer Frame");
            await context.WaitAsync(() => !inner.IsLoaded);
            int detachedNotifications = notifications;
            inner.Navigation.Navigate(typeof(LocalizationTestPage));
            Check(notifications == detachedNotifications, "The old child retained a back-navigation subscription");

            outer.Navigation.Navigate(typeof(BackNavigationTestPage));
            var replacement = (BackNavigationTestPage)outer.Navigation.Content;
            await context.WaitAsync(() => replacement.IsLoaded);
            replacement.Navigation.Navigate(typeof(LocalizationTestPage));
            replacement.Navigation.Navigate(typeof(LocalizationTestPage));
            Check(outer.CanGoBack, "Replacing the child did not refresh back availability");
            host.TestSurface.Child = null;
            await context.WaitAsync(() => !outer.IsLoaded);
            detachedNotifications = notifications;
            replacement.Navigation.Navigate(typeof(LocalizationTestPage));
            Check(notifications == detachedNotifications, "Unloading retained Frame or child subscriptions");
            host.TestSurface.Child = outer;
            await context.WaitAsync(() => outer.IsLoaded && replacement.IsLoaded);
            await context.WaitForLayoutAsync();
            detachedNotifications = notifications;
            replacement.Navigation.Navigate(typeof(LocalizationTestPage));
            Check(notifications > detachedNotifications && outer.CanGoBack, "Reloading did not restore navigation subscriptions");
            context.Evidence["NestedFrameBackPriorityCancellationParametersAndLifecycleVerified"] = true;
        }
        finally { host.TestSurface.Child = null; }
    }

}
