using System.Globalization;
using System.Text;
using CamtasiaCleanup.Engine.Planning;

namespace CamtasiaCleanup.Engine.Export;

/// <summary>Writes the cut list. Times are on the ORIGINAL timeline, so they can be checked against the source clip.</summary>
public static class CutListCsv
{
    public static string Build(EditPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("start (orig),end (orig),length s,action,reason");
        // What was done (included) plus every CHECK, so nothing flagged for review goes missing.
        foreach (var a in plan.Actions.Where(a => a.Included || a.Kind == ActionKind.Check).OrderBy(a => a.Start))
        {
            string action = a.Kind == ActionKind.Check && a.Included ? "cut" : a.KindLabel;
            sb.Append(Mmss(a.Start)).Append(',').Append(Mmss(a.End)).Append(',')
              .Append(Math.Round(a.Length, 2).ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
              .Append(action).Append(',').AppendLine(Quote(a.Reason));
        }
        return sb.ToString();
    }

    /// <summary>
    /// The cut list of a project. One clip gives the same list as <see cref="Build(EditPlan)"/>. Several clips get a
    /// leading clip column, and times are positions on the original project timeline, so they match what Camtasia shows.
    /// </summary>
    public static string Build(ProjectPlan project)
    {
        if (project.Clips.Count == 1) return Build(project.Clips[0]);
        var sb = new StringBuilder();
        sb.AppendLine("clip,start (orig),end (orig),length s,action,reason");
        for (int i = 0; i < project.Clips.Count; i++)
        {
            var plan = project.Clips[i];
            double offset = (double)plan.Clip.TimelineStart / plan.Clip.EditRate;
            if (plan.Unchanged)
            {
                sb.Append(i + 1).Append(',').Append(Mmss(offset)).Append(',').Append(Mmss(offset + plan.OriginalSeconds)).Append(',')
                  .Append(Math.Round(plan.OriginalSeconds, 2).ToString("0.##", CultureInfo.InvariantCulture)).Append(",left as it was,")
                  .AppendLine(Quote("no speech found in this clip"));
                continue;
            }
            foreach (var a in plan.Actions.Where(a => a.Included || a.Kind == ActionKind.Check).OrderBy(a => a.Start))
            {
                string action = a.Kind == ActionKind.Check && a.Included ? "cut" : a.KindLabel;
                sb.Append(i + 1).Append(',').Append(Mmss(offset + a.Start)).Append(',').Append(Mmss(offset + a.End)).Append(',')
                  .Append(Math.Round(a.Length, 2).ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                  .Append(action).Append(',').AppendLine(Quote(a.Reason));
            }
        }
        return sb.ToString();
    }

    /// <summary>m:ss.cc, rounded to hundredths first so 59.999 reads 1:00.00 rather than 0:60.00.</summary>
    public static string Mmss(double seconds)
    {
        long cs = (long)Math.Round(seconds * 100, MidpointRounding.AwayFromZero);
        return $"{cs / 6000}:{(cs % 6000 / 100.0).ToString("00.00", CultureInfo.InvariantCulture)}";
    }

    private static string Quote(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
