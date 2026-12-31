using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Tests.View.Host;
using Xunit;
using Xunit.Abstractions;

namespace Tests.View
{
    /// <summary>
    /// WPF throws IndexOutOfRangeException from Grid.SetFinalSizeMaxDiscrepancy when a star sized
    /// definition that has a maximum gets its maximum plus a floating point rounding error.
    /// </summary>
    public class StarColumnWithMaximumTests
    {
        private readonly ITestOutputHelper _output;

        public StarColumnWithMaximumTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void AutoColumnWithMaximum_OneUlpAboveItsMaximum_IsArrangedWithoutException()
        {
            StaThread.Run(() =>
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = GridLength.Auto,
                    MinWidth = 0.05,
                    MaxWidth = 0.1,
                });
                grid.Children.Add(new Border { Width = 1 });
                double width = Math.BitIncrement(0.1);

                grid.Measure(new Size(width, 10));
                grid.Arrange(new Rect(0, 0, width, 10));

                Assert.Equal(0.1, grid.ColumnDefinitions[0].ActualWidth, 9);
            });
        }

        [Fact]
        public void XamlFiles_DoNotDependOnAStarDefinitionThatHasAMaximum()
        {
            var root = FindRepositoryRoot();
            var offenders = FindOffenders(root);
            _output.WriteLine("repository root: " + root + ", xaml files checked: " + _scannedFiles);

            Assert.True(offenders.Count == 0,
                "a star sized row or column with a maximum can crash WPF, size it Auto instead:"
                + Environment.NewLine + string.Join(Environment.NewLine, offenders));
        }

        // number of xaml files seen by the last scan, only for the test log
        private static int _scannedFiles;

        // a definitions group is risky when it has star definitions and every one of them has a maximum
        private static List<string> FindOffenders(string root)
        {
            var offenders = new List<string>();
            foreach (var file in EnumerateXamlFiles(root))
            {
                _scannedFiles++;
                var document = XDocument.Load(file, LoadOptions.SetLineInfo);
                foreach (var group in document.Descendants())
                {
                    // in xaml the element is written as Grid.ColumnDefinitions, so the local name keeps the prefix
                    var isColumnGroup = group.Name.LocalName.EndsWith("ColumnDefinitions", StringComparison.Ordinal);
                    if (!isColumnGroup && !group.Name.LocalName.EndsWith("RowDefinitions", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var hasStar = false;
                    var hasStarWithoutMaximum = false;
                    foreach (var definition in group.Elements())
                    {
                        var isColumn = definition.Name.LocalName == "ColumnDefinition";
                        if (!isColumn && definition.Name.LocalName != "RowDefinition")
                        {
                            continue;
                        }

                        var size = definition.Attribute(isColumn ? "Width" : "Height")?.Value;
                        if (size != null && !size.Trim().EndsWith("*"))
                        {
                            continue;
                        }

                        hasStar = true;
                        var maximum = definition.Attribute(isColumn ? "MaxWidth" : "MaxHeight")?.Value;
                        if (!IsFiniteNumber(maximum))
                        {
                            hasStarWithoutMaximum = true;
                        }
                    }

                    if (hasStar && !hasStarWithoutMaximum)
                    {
                        var lineInfo = (System.Xml.IXmlLineInfo)group;
                        var location = file.Substring(root.Length + 1);
                        if (lineInfo.HasLineInfo())
                        {
                            location += ":" + lineInfo.LineNumber;
                        }

                        offenders.Add(location);
                    }
                }
            }

            return offenders;
        }

        private static bool IsFiniteNumber(string? text)
        {
            if (text == null || !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }

            return !double.IsInfinity(number) && !double.IsNaN(number);
        }

        private static IEnumerable<string> EnumerateXamlFiles(string directory)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.xaml"))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(child);
                if (name == ".git" || name == ".vs" || name == "bin" || name == "obj")
                {
                    continue;
                }

                foreach (var file in EnumerateXamlFiles(child))
                {
                    yield return file;
                }
            }
        }

        private static string FindRepositoryRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Ui", "Ui.csproj")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException(
                "the repository root was not found above " + AppContext.BaseDirectory);
        }
    }
}
