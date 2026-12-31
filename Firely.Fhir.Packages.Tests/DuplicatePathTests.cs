using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Pkg = Firely.Fhir.Packages.Packaging;

namespace Firely.Fhir.Packages.Tests
{
    [TestClass]
    public class DuplicatePathTests
    {
        private static FileEntry entry(string path, string content = "{}") => new(path, Encoding.UTF8.GetBytes(content));

        private static string norm(string p) => p.Replace('\\', '/');

        private static string json(string id) => $"{{\"resourceType\":\"Patient\",\"id\":\"{id}\"}}";

        private static string newTempFolder()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ft402-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void write(string root, string rel, string content)
        {
            var full = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        [TestMethod]
        public void CreatePackage_throws_ArgumentException_naming_path_when_two_entries_share_a_path()
        {
            var entries = new[] { entry("package/dup.json", "{\"a\":1}"), entry("package/dup.json", "{\"a\":2}") };

            Action act = () => Pkg.CreatePackage(entries, moveToPackageFolder: false);

            act.Should().Throw<ArgumentException>().WithMessage("*package/dup.json*");
        }

        [TestMethod]
        public void CreatePackage_message_lists_both_case_variants()
        {
            var entries = new[] { entry("package/A.json"), entry("package/a.json") };

            Action act = () => Pkg.CreatePackage(entries, moveToPackageFolder: false);

            act.Should().Throw<ArgumentException>().WithMessage("*package/A.json*").WithMessage("*package/a.json*");
        }

        [TestMethod]
        public void CreatePackage_message_lists_both_separator_variants()
        {
            var entries = new[] { entry("package\\a.json"), entry("package/a.json") };

            Action act = () => Pkg.CreatePackage(entries, moveToPackageFolder: false);

            act.Should().Throw<ArgumentException>().WithMessage("*package\\a.json*").WithMessage("*package/a.json*");
        }

        [TestMethod]
        public void CreatePackage_message_lists_every_path_of_two_separate_collision_groups()
        {
            var entries = new[]
            {
                entry("package/A.json"), entry("package/a.json"),
                entry("package/other/x.txt"), entry("package\\other\\x.txt"),
                entry("package/unique.json"),
            };

            Action act = () => Pkg.CreatePackage(entries, moveToPackageFolder: false);

            var ex = act.Should().Throw<ArgumentException>().Which;
            ex.Message.Should().Contain("package/A.json").And.Contain("package/a.json")
                .And.Contain("package/other/x.txt").And.Contain("package\\other\\x.txt");
            ex.Message.Should().NotContain("unique.json");
        }

        [TestMethod]
        public void CreatePackage_with_manifest_throws_ArgumentException_naming_path_on_duplicate()
        {
            var manifest = new PackageManifest("my.pkg", "1.0.0");
            var entries = new[] { entry("package/dup.json"), entry("package/dup.json") };

            Action act = () => Pkg.CreatePackage(manifest, entries, moveToPackageFolder: false);

            act.Should().Throw<ArgumentException>().WithMessage("*package/dup.json*");
        }

        [TestMethod]
        public void CreatePackage_without_collisions_keeps_paths_and_contents()
        {
            var input = new[]
            {
                entry("package/a.json", json("a")),
                entry("package/b.json", json("b")),
                entry("package/other/c.txt", "hello"),
            };

            var bytes = Pkg.CreatePackage(input, moveToPackageFolder: false);

            using var ms = new MemoryStream(bytes);
            var output = Pkg.ExtractFiles(ms).ToList();

            output.Select(e => norm(e.FilePath)).Should().BeEquivalentTo(input.Select(e => e.FilePath));
            foreach (var expected in input)
            {
                var actual = output.Single(e => norm(e.FilePath) == expected.FilePath);
                Encoding.UTF8.GetString(actual.Buffer).Should().Be(Encoding.UTF8.GetString(expected.Buffer));
            }
        }

        [TestMethod]
        public void PackFolder_throws_naming_path_and_leaves_no_output_when_files_collide()
        {
            var root = newTempFolder();
            try
            {
                // both flatten to package/same.json
                write(root, Path.Combine("one", "same.json"), json("one"));
                write(root, Path.Combine("two", "same.json"), json("two"));
                var target = Path.Combine(root, "out", "collide");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var tgz = Path.ChangeExtension(target, ".tgz");

                Action act = () => Pkg.PackFolder(target, root);

                act.Should().Throw<ArgumentException>().Where(e => e.Message.Contains("same.json"));
                File.Exists(tgz).Should().BeFalse("no partial package may be left behind");
                Directory.GetFiles(Path.GetDirectoryName(target)!).Should().BeEmpty();
            }
            finally { Directory.Delete(root, true); }
        }

        [TestMethod]
        public void PackFolder_with_organize_overload_throws_ArgumentException_and_leaves_no_output_on_collision()
        {
            var root = newTempFolder();
            var outDir = newTempFolder();
            try
            {
                write(root, Path.Combine("one", "same.json"), json("one"));
                write(root, Path.Combine("two", "same.json"), json("two"));
                var target = Path.Combine(outDir, "custom");
                Func<FileEntry, FileEntry> organize = f => new FileEntry("package/" + Path.GetFileName(f.FilePath), f.Buffer);

                Action act = () => Pkg.PackFolder(target, root, organize);

                act.Should().Throw<ArgumentException>().Where(e => e.Message.Contains("package/same.json"));
                File.Exists(Path.ChangeExtension(target, ".tgz")).Should().BeFalse();
                Directory.GetFiles(outDir).Should().BeEmpty();
            }
            finally { Directory.Delete(root, true); Directory.Delete(outDir, true); }
        }

        [TestMethod]
        public void PackFolder_with_existing_package_index_json_yields_exactly_one_index_entry()
        {
            var root = newTempFolder();
            try
            {
                write(root, Path.Combine("package", "patient.json"), json("p1"));
                write(root, Path.Combine("package", ".index.json"), "{\"index-version\":1,\"files\":[]}");
                var outDir = newTempFolder();
                var tgz = Pkg.PackFolder(Path.Combine(outDir, "withindex"), root);

                var entries = Pkg.ExtractFiles(tgz).ToList();

                entries.Count(e => norm(e.FilePath) == "package/.index.json").Should().Be(1);
                entries.Should().Contain(e => norm(e.FilePath) == "package/patient.json");
                Directory.Delete(outDir, true);
            }
            finally { Directory.Delete(root, true); }
        }

        [TestMethod]
        public void PackFolder_without_collisions_packs_all_files_with_original_contents()
        {
            var root = newTempFolder();
            var outDir = newTempFolder();
            try
            {
                write(root, "patient.json", json("p1"));
                write(root, "notes.txt", "some notes");
                var tgz = Pkg.PackFolder(Path.Combine(outDir, "ok"), root);

                var entries = Pkg.ExtractFiles(tgz).ToList();

                var patient = entries.Single(e => norm(e.FilePath) == "package/patient.json");
                Encoding.UTF8.GetString(patient.Buffer).Should().Be(json("p1"));
                var notes = entries.Single(e => norm(e.FilePath) == "package/other/notes.txt");
                Encoding.UTF8.GetString(notes.Buffer).Should().Be("some notes");
                entries.Select(e => norm(e.FilePath)).Should().OnlyHaveUniqueItems();
            }
            finally { Directory.Delete(root, true); Directory.Delete(outDir, true); }
        }
    }
}
