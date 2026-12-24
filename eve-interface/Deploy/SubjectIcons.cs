using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Deploy;

// One subject's icon: the word its hover says, what it shows, the tint behind it and its shapes, drawn on a 48 square.
public sealed record SubjectIcon(string Word, string Picture, string Tint, string Shapes);

// The one set of icons for what a thing is about, on the web interface and in the panel by the clock. Each is original but GitHub's, which is
// GitHub's own file, unchanged. decision-each-change-says-what-it-is-about
public static class SubjectIcons
{
    public const string GitHub = "GitHub";

    // GitHub's mark from its own Octicons 19.44.0, mark-github-24.svg; its terms let it say a project works with GitHub, in black or white alone.
    private const string GitHubMark = "<path d='M10.226 17.284c-2.965-.36-5.054-2.493-5.054-5.256 0-1.123.404-2.336 1.078-3.144-.292-.741-.247-2.314.09-2.965.898-.112 2.111.36 2.83 1.01.853-.269 1.752-.404 2.853-.404 1.1 0 1.999.135 2.807.382.696-.629 1.932-1.1 2.83-.988.315.606.36 2.179.067 2.942.72.854 1.101 2 1.101 3.167 0 2.763-2.089 4.852-5.098 5.234.763.494 1.28 1.572 1.28 2.807v2.336c0 .674.561 1.056 1.235.786 4.066-1.55 7.255-5.615 7.255-10.646C23.5 6.188 18.334 1 11.978 1 5.62 1 .5 6.188.5 12.545c0 4.986 3.167 9.12 7.435 10.669.606.225 1.19-.18 1.19-.786V20.63a2.9 2.9 0 0 1-1.078.224c-1.483 0-2.359-.808-2.987-2.313-.247-.607-.517-.966-1.034-1.033-.27-.023-.359-.135-.359-.27 0-.27.45-.471.898-.471.652 0 1.213.404 1.797 1.235.45.651.921.943 1.483.943.561 0 .92-.202 1.437-.719.382-.381.674-.718.944-.943'/>";

    public static readonly IReadOnlyList<SubjectIcon> All =
    [
        new("Error", "A magnifying glass over a crack", "#fde3e1",
            "<path d='M4 37l9-3 4 4 6-5 5 5 6-4 10 3' fill='none' stroke='#8a4b3a' stroke-width='2.4' stroke-linejoin='round' stroke-linecap='round'/><path d='M29 28l11 11' stroke='#6b4a2b' stroke-width='5' stroke-linecap='round'/><circle cx='21' cy='20' r='12' fill='#d7f0ff' stroke='#c0392b' stroke-width='3.2'/><path d='M22 9l-4 7 6 4-5 5 3 6' fill='none' stroke='#8a4b3a' stroke-width='2.4' stroke-linejoin='round' stroke-linecap='round'/>"),
        new("Cost", "A piggy bank with a bandage", "#ffe3ee",
            "<path d='M39 20q5-1 4 4' fill='none' stroke='#d9688f' stroke-width='2.4' stroke-linecap='round'/><rect x='14' y='33' width='5' height='8' rx='2' fill='#d9688f'/><rect x='29' y='33' width='5' height='8' rx='2' fill='#d9688f'/><ellipse cx='25' cy='25' rx='15' ry='11.5' fill='#f48fb1'/><path d='M13 17l-1-7 8 4z' fill='#d9688f'/><rect x='6' y='22' width='7' height='8' rx='3' fill='#d9688f'/><circle cx='15.5' cy='22' r='1.7' fill='#40202c'/><path d='M22 10h9' stroke='#e0a800' stroke-width='3.4' stroke-linecap='round'/><g transform='rotate(-28 30 25)'><rect x='22' y='21.5' width='16' height='7' rx='3.5' fill='#f5d0a0' stroke='#b98147' stroke-width='1.2'/><rect x='27.5' y='22' width='5' height='6' fill='#fbe7cb'/></g>"),
        new("Security", "A bloodhound with its nose down", "#e4ecd9",
            "<path d='M31 13q9 1 9 10v18h-6v-9H22' fill='#a8703a'/><path d='M40 20q5-3 3-9' fill='none' stroke='#a8703a' stroke-width='3' stroke-linecap='round'/><path d='M34 14L18 17q-6 3-8 13l-3 6q-1 4 4 4h6q4-1 5-6l8-6z' fill='#c98a4b'/><path d='M20 16q8 1 7 11 0 8-4 8-5-1-5-9z' fill='#7a4a21'/><ellipse cx='8.5' cy='37.5' rx='3.4' ry='2.8' fill='#2b1a10'/><circle cx='14.5' cy='26' r='1.7' fill='#2b1a10'/><path d='M4 43h26' stroke='#6e8f4e' stroke-width='2.4' stroke-linecap='round' stroke-dasharray='4 4'/><rect x='34' y='34' width='6' height='8' rx='2' fill='#8a5a2c'/>"),
        new("DevOps", "A crossing guard's stop sign", "#ffe9d6",
            "<path d='M24 27v17' stroke='#8a5a2c' stroke-width='4' stroke-linecap='round'/><path d='M17.5 4h13l9 9v11l-9 9h-13l-9-9V13z' fill='#fff'/><path d='M18.4 6h11.2l7.9 7.9v9.2L29.6 31H18.4l-7.9-7.9v-9.2z' fill='#d93025'/><path d='M19 20v-6.2a1.5 1.5 0 013 0V12a1.5 1.5 0 013 0v1a1.5 1.5 0 013 0v2a1.4 1.4 0 012.8 0v5q0 6-6 6-3.500-1-7.300-6.500 0-2.500 1.500-1.800z' fill='#fff'/><path d='M16 41q2-6 8-6t8 6z' fill='#f7b32b'/>"),
        new("Documentation", "A pencil worn to a stub", "#fff3cf",
            "<path d='M7 41h22' stroke='#5a5a5a' stroke-width='2.400' stroke-linecap='round'/><path d='M7 41q4-5 7 0t7-1' fill='none' stroke='#5a5a5a' stroke-width='2'/><g transform='rotate(45 28 24)'><rect x='22' y='7' width='12' height='7' rx='3' fill='#f48fb1'/><rect x='22' y='12' width='12' height='5' fill='#b8bec6'/><path d='M22 14.500h12' stroke='#7f8790' stroke-width='1'/><rect x='22' y='17' width='12' height='11' fill='#f7b32b'/><rect x='26' y='17' width='4' height='11' fill='#ffcf5c'/><path d='M22 28l6 11 6-11z' fill='#f5d9b0'/><path d='M26 35.300h4L28 39z' fill='#333'/></g>"),
        new("Interface", "A mechanical hand with its pencil", "#dcefff",
            "<path d='M10 44l1-9 9-5 8 6-2 8z' fill='#5b7083'/><circle cx='18' cy='34' r='5' fill='#90a7ba' stroke='#3f5364' stroke-width='1.600'/><path d='M20 30l4-10 8-2' fill='none' stroke='#7990a4' stroke-width='5.500' stroke-linejoin='round' stroke-linecap='round'/><path d='M23 34l8-5 3-7' fill='none' stroke='#90a7ba' stroke-width='5' stroke-linejoin='round' stroke-linecap='round'/><g fill='#3f5364'><circle cx='24' cy='20' r='1.900'/><circle cx='31' cy='29' r='1.900'/></g><path d='M40 5l4 3-14 21-5 3 1-6z' fill='#f7b32b'/><path d='M40 5l4 3-2 3-4-3z' fill='#f48fb1'/><path d='M25 32l.500-3 2 1.500z' fill='#333'/>"),
        new("Testing", "A beaker boiling over", "#e0f7ea",
            "<path d='M17 9h14M19 9v9L9 36q-2 6 4 6h22q6 0 4-6L29 18V9' fill='#f3fbff' stroke='#4c6a78' stroke-width='2.400' stroke-linejoin='round' stroke-linecap='round'/><path d='M16.500 25h15l6 11.500q1.200 4-2.500 4H13q-3.700 0-2.500-4z' fill='#34c77b'/><path d='M19 19q-6-1-8-6-5 0-5 5 0 4 5 5l5 0z' fill='#7ee2ac'/><g fill='#34c77b'><circle cx='24' cy='5.500' r='3.200'/><circle cx='31.500' cy='4.500' r='2'/><circle cx='16.500' cy='4.500' r='2.300'/><circle cx='7' cy='28' r='1.800'/></g><g fill='#c9f7de'><circle cx='20' cy='33' r='2.200'/><circle cx='28' cy='30' r='1.700'/><circle cx='26' cy='36' r='1.300'/></g>"),
        new("Hardware", "A computer with a fire in its screen", "#ffe4d1",
            "<path d='M18 36h12l2 6H16z' fill='#77838f'/><path d='M12 42.500h24' stroke='#55606b' stroke-width='3' stroke-linecap='round'/><rect x='4' y='7' width='40' height='29' rx='3.500' fill='#55606b'/><rect x='7' y='10' width='34' height='23' rx='1.500' fill='#33201a'/><path d='M24 11q8 7 8 14 0 8-8 8t-8-8q0-4 3-7 1 3 3 3 1-5 2-10z' fill='#ff7a1a'/><path d='M24.500 20q4 4 4 8 0 5-4.500 5t-4.500-5q0-3 2-4 1 2 2 1z' fill='#ffd23f'/><path d='M13 32l22-2M13 30l22 2' stroke='#8a5a2c' stroke-width='2.600' stroke-linecap='round'/>"),
        new("Governance", "A rubber stamp", "#ece4fb",
            "<path d='M20 19h8l2 9H18z' fill='#8a5a2c'/><circle cx='24' cy='12' r='7.500' fill='#a8703a'/><path d='M20 9q2-2.500 5-2' stroke='#d9a870' stroke-width='2' fill='none' stroke-linecap='round'/><rect x='10' y='27' width='28' height='7' rx='2.500' fill='#6b4a2b'/><rect x='12' y='34' width='24' height='3' fill='#7b4bd1'/><path d='M8 43h32' stroke='#7b4bd1' stroke-width='3' stroke-linecap='round'/>"),
        new("Devil's Advocate", "A small devil with a pitchfork", "#fbe0dc",
            "<path d='M41 8v34' stroke='#5a4a4a' stroke-width='2.600' stroke-linecap='round'/><path d='M35.500 7v6q0 4 5.500 4t5.500-4V7' fill='none' stroke='#5a4a4a' stroke-width='2.600' stroke-linejoin='round' stroke-linecap='round'/><path d='M8 6q-2 8 5 11M28 6q2 8-5 11' fill='#f7d9a0' stroke='#b8842f' stroke-width='1.600' stroke-linejoin='round'/><path d='M6 44q0-13 12-13t12 13z' fill='#b3261e'/><circle cx='18' cy='22' r='11.500' fill='#e2483d'/><path d='M10.500 17l6 3M25.500 17l-6 3' stroke='#4a0f0b' stroke-width='2.400' stroke-linecap='round'/><circle cx='14' cy='22.500' r='1.800' fill='#4a0f0b'/><circle cx='22' cy='22.500' r='1.800' fill='#4a0f0b'/><path d='M12.500 27q5.500 4.500 11 0' fill='none' stroke='#4a0f0b' stroke-width='2' stroke-linecap='round'/><path d='M29 39l12-6' stroke='#e2483d' stroke-width='4' stroke-linecap='round'/>"),
        new("Prompt Expert", "A speech bubble under a red pen", "#e3f0ff",
            "<path d='M8 6h28q5 0 5 5v15q0 5-5 5H21l-9 9v-9H8q-5 0-5-5V11q0-5 5-5z' fill='#ffffff' stroke='#4a6fa5' stroke-width='2.400' stroke-linejoin='round'/><path d='M10 14h22M10 24h11' stroke='#4a6fa5' stroke-width='2.600' stroke-linecap='round'/><path d='M9 19h17' stroke='#a9bfdc' stroke-width='2.600' stroke-linecap='round'/><path d='M8 20.500l19-3' stroke='#d93025' stroke-width='2.200' stroke-linecap='round'/><g transform='rotate(-38 34 31)'><rect x='31' y='17' width='7' height='20' rx='2' fill='#d93025'/><path d='M31 37h7l-3.500 7z' fill='#f7d9a0'/><path d='M33.500 42h2l-1 2z' fill='#4a0f0b'/></g>"),
        new("Developer", "A whistle", "#d9f3f5",
            "<circle cx='19' cy='28' r='12.500' fill='#f7b32b'/><path d='M19 15.500h23q2 0 2 2V22q0 2-2 2H30' fill='#f7b32b'/><path d='M29 15.500h6v5h-6z' fill='#7a4a00'/><circle cx='19' cy='28' r='6.500' fill='#d98e04'/><circle cx='20.500' cy='29' r='3' fill='#fff2cc'/><path d='M8 19q-4-3-3-8' fill='none' stroke='#c0392b' stroke-width='2.400' stroke-linecap='round'/><g stroke='#2a9d8f' stroke-width='2.600' stroke-linecap='round'><path d='M32 11V5M25 11l-3-5M39 11l3-5'/></g>"),
        new("Veracity", "A raised eyebrow", "#e3e8ff",
            "<circle cx='24' cy='26' r='16' fill='#ffd45e'/><g fill='#fff' stroke='#3a2f12' stroke-width='1.400'><ellipse cx='17.500' cy='26' rx='4' ry='3.400'/><ellipse cx='31' cy='24' rx='4.400' ry='5'/></g><circle cx='18.500' cy='26.300' r='1.800' fill='#3a2f12'/><circle cx='32' cy='24.500' r='2.200' fill='#3a2f12'/><path d='M12 20.500l10 1' stroke='#3a2f12' stroke-width='3' stroke-linecap='round'/><path d='M25 13q6-6 12 0' fill='none' stroke='#3a2f12' stroke-width='3' stroke-linecap='round'/><path d='M18 35q6 1 11-2' fill='none' stroke='#3a2f12' stroke-width='2.600' stroke-linecap='round'/>"),
        new("Memory", "An ant carrying a leaf", "#e6f4d3",
            "<path d='M10 41l5-9M22 42v-9M33 41l-4-9M38 40l-5-8' fill='none' stroke='#5b2c14' stroke-width='2.4' stroke-linecap='round'/><ellipse cx='12' cy='30' rx='8.5' ry='6.5' fill='#8a3f1d'/><circle cx='24' cy='30' r='5' fill='#a34e26'/><circle cx='34.5' cy='28' r='6' fill='#8a3f1d'/><circle cx='36.500' cy='26.500' r='1.700' fill='#fff'/><path d='M38 23l4-4M40 25l5-1' fill='none' stroke='#5b2c14' stroke-width='2' stroke-linecap='round'/><path d='M26 27l-1-8' stroke='#5b2c14' stroke-width='2.400' stroke-linecap='round'/><path d='M4 14Q14 0 38 5 34 23 14 21 7 20 4 14z' fill='#3fa34d'/><path d='M4 14q16 2 30-7M16 14l2-6M24 12l4 5' fill='none' stroke='#bfe8a8' stroke-width='1.800' stroke-linecap='round'/>"),
        new("Deploy", "A rocket leaving a scorch mark", "#e2e6fb",
            "<ellipse cx='24' cy='43' rx='17' ry='3.500' fill='#4a4038'/><path d='M12 41l-4-3M36 41l4-3' stroke='#4a4038' stroke-width='2.400' stroke-linecap='round'/><path d='M18 29q-3 6 1 11 1-3 3-3 1 3 2 5 1-2 2-5 2 0 3 3 4-5 1-11z' fill='#ff7a1a'/><path d='M21 29q-1 5 3 9 4-4 3-9z' fill='#ffd23f'/><path d='M16 17l-7 8v7l8-4zM32 17l7 8v7l-8-4z' fill='#d93025'/><path d='M24 1q9 8 9 18 0 6-3 11H18q-3-5-3-11 0-10 9-18z' fill='#f3f6fa' stroke='#8292a6' stroke-width='1.600'/><path d='M24 1q5 4.500 7.300 10H16.700Q19 5.500 24 1z' fill='#d93025'/><circle cx='24' cy='18' r='4' fill='#5cc3f2' stroke='#5b7083' stroke-width='2'/>"),
        new("Queue", "A stack of plates starting to tip", "#dff3f1",
            "<path d='M8 43h32' stroke='#8a5a2c' stroke-width='3' stroke-linecap='round'/><g stroke='#ffffff' stroke-width='1.200'><path d='M9 35h28q-1 6-8 6H17q-7 0-8-6z' fill='#2a9d8f'/><g transform='rotate(4 24 30)'><path d='M11 28h28q-1 6-8 6H19q-7 0-8-6z' fill='#f7b32b'/></g><g transform='rotate(10 26 22)'><path d='M14 20h28q-1 6-8 6H22q-7 0-8-6z' fill='#d9688f'/></g><g transform='rotate(19 30 14)'><path d='M18 11h28q-1 6-8 6H26q-7 0-8-6z' fill='#4a7fd6'/></g></g><path d='M9 10q-3 5-1 10M14 7q-2 3-2 6' fill='none' stroke='#7990a4' stroke-width='2.200' stroke-linecap='round'/>"),
    ];

    // Every word a change may say it is about.
    public static IEnumerable<string> Words => All.Select(icon => icon.Word).Append(GitHub);

    // The icon as an SVG of its own, square; a word not in the set, or none, is a plain dot rather than a guess. The ink is GitHub's mark's alone.
    public static string Svg(string? word, string ink)
    {
        if (word == GitHub)
            return $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24' fill='{ink}'>{GitHubMark}</svg>";
        var icon = All.FirstOrDefault(known => known.Word == word);
        return "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 48 48'>" + (icon is null
            ? "<circle cx='24' cy='24' r='7' fill='#8a94a3'/>"
            : $"<rect width='48' height='48' rx='12' fill='{icon.Tint}'/><g transform='translate(4 3.6) scale(.84)'>{icon.Shapes}</g>") + "</svg>";
    }

    // The set as the page's script reads it, each word's SVG, the dot under the empty word.
    public static string Json()
        => System.Text.Json.JsonSerializer.Serialize(Words.Append(string.Empty).ToDictionary(word => word, word => Svg(word, "currentColor")));
}
