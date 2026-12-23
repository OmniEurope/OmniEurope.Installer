using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Finds what a reader of a rendered page would see as broken: a text cut by its own control or by the edge of the
/// page, and two controls drawn over each other. Used with <c>/render-pages</c> only.
/// </summary>
internal static class LayoutCheck
{
    /// <summary>One line per problem among the visible controls of <paramref name="container"/>, at every depth; none when the page is sound.</summary>
    public static IEnumerable<string> Problems(Control container)
    {
        Control[] visible = container.Controls.Cast<Control>().Where(control => control.Visible).ToArray();
        for (int index = 0; index < visible.Length; index++)
        {
            Control control = visible[index];
            if (IsCut(control))
            {
                yield return $"text cut: {Describe(control)}";
            }

            if (!container.ClientRectangle.Contains(control.Bounds))
            {
                yield return $"out of the page: {Describe(control)}";
            }

            foreach (Control other in visible.Skip(index + 1).Where(other => Drawn(other).IntersectsWith(Drawn(control))))
            {
                yield return $"overlap: {Describe(control)} and {Describe(other)}";
            }

            foreach (string problem in Problems(control))
            {
                yield return problem;
            }
        }
    }

    // A label wraps inside its width; the text of a button, a check box or a radio button stays on one line.
    private static bool IsCut(Control control)
    {
        if (control is Label label)
        {
            return label.Text.Length > 0 && label.Height < TextSize(label).Height;
        }

        if (control is not ButtonBase)
        {
            return false;
        }

        Size text = TextRenderer.MeasureText(control.Text, control.Font);
        return text.Width > control.Width || text.Height > control.Height;
    }

    // A label may be taller than its text, to leave room for a longer one: only the text is seen.
    private static Rectangle Drawn(Control control) =>
        control is Label { Text.Length: > 0 } label ? new Rectangle(label.Location, TextSize(label)) : control.Bounds;

    private static Size TextSize(Label label) => label.GetPreferredSize(new Size(label.Width, 0));

    private static string Describe(Control control) => $"{control.GetType().Name} '{control.Text}' {control.Bounds}";
}
