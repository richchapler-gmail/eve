using System;
using System.Collections.Generic;

namespace maas.Data;

// Apart from the panel so the bar's rule can be tested without a window: actions from the left edge, filters to the right edge,
// and when the two meet the filters give way rather than covering a button. eve-documentation/DECISIONS.md#decision-buttons-left-filters-right
public static class PageBarLayout
{
    public readonly record struct Arrangement(IReadOnlyList<double> X, double Width);

    public static Arrangement Arrange(IReadOnlyList<(double Width, bool AtRight)> items, double available, double spacing, double groupGap)
    {
        var x = new double[items.Count];
        double leftEnd = 0, rightWidth = 0;
        int leftCount = 0, rightCount = 0;

        for (int index = 0; index < items.Count; index++)
        {
            // A collapsed item takes no room and no spacing, so hiding Cancel does not leave a gap.
            if (items[index].Width <= 0)
                continue;
            if (items[index].AtRight)
            {
                rightWidth += (rightCount++ > 0 ? spacing : 0) + items[index].Width;
                continue;
            }

            leftEnd += leftCount++ > 0 ? spacing : 0;
            x[index] = leftEnd;
            leftEnd += items[index].Width;
        }

        double between = leftCount > 0 && rightCount > 0 ? groupGap : 0;
        double width = leftEnd + between + rightWidth;
        double rightStart = Math.Max(leftEnd + between, (double.IsInfinity(available) ? width : available) - rightWidth);

        double next = rightStart;
        for (int index = 0; index < items.Count; index++)
        {
            if (!items[index].AtRight || items[index].Width <= 0)
                continue;
            x[index] = next;
            next += items[index].Width + spacing;
        }

        return new Arrangement(x, width);
    }
}
