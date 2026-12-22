#nullable enable

using System;

namespace Cerith.WidgetHost;

internal static class WidgetLaunchGate
{
    internal static bool TryStart<T>(bool secondaryOnly, Func<T?> findSecondary, Func<bool> acquire,
        Action notifyOwner, out T? display) where T : class
    {
        // A missing requested screen is a no-op, even when another instance is already open.
        display = secondaryOnly ? findSecondary() : null;
        if (secondaryOnly && display is null) return false;
        if (acquire()) return true;
        notifyOwner();
        return false;
    }
}
