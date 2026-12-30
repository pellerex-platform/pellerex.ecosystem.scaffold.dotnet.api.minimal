using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommonLibrary.Extensions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// How the cluster runs the app, read as text from the chart's values file for each environment
    /// and its deployment template (infrastructure/Helm), from the Dockerfile and from the release
    /// file (.github/workflows/cd.yaml): installed under a name of its own, as the image's own
    /// limited user, never root, on a read-only disk with no way to gain more rights, with the vault
    /// mounted where the app reads its secrets, with its sizes declared and no processor limit, with
    /// no key to the cluster's own API, with names short enough for Kubernetes however long the app's
    /// own name is, with its three health addresses checked and never its database check, and with a
    /// wait and time enough to finish its calls when a pod leaves.
    /// Comment lines and empty lines are left out of each block, so only the settings themselves
    /// are compared.
    /// </summary>
    public class ChartValuesTests
    {
        private const string Dockerfile = "Dockerfile";
        private const string StageStart = "FROM ";
        private const string CopyStep = "COPY ";
        private const string EntryPointStep = "ENTRYPOINT ";
        private const string ImageUserLine = "USER $APP_UID";

        private const string PodSecurity = """
            podSecurityContext:
              runAsNonRoot: true
              runAsUser: 1654
              runAsGroup: 1654
              fsGroup: 1654
              seccompProfile:
                type: RuntimeDefault
            """;

        private const string ContainerSecurity = """
            securityContext:
              allowPrivilegeEscalation: false
              readOnlyRootFilesystem: true
              runAsNonRoot: true
              capabilities:
                drop:
                  - ALL
            """;

        private const string StartupCheck = """
            startupProbe:
              httpGet:
                path: /health/startup
                port: http
              periodSeconds: 5
              failureThreshold: 24
            """;

        private const string ReadinessCheck = """
            readinessProbe:
              httpGet:
                path: /health/ready
                port: http
              periodSeconds: 60
              timeoutSeconds: 5
              failureThreshold: 2
            """;

        private const string LivenessCheck = """
            livenessProbe:
              httpGet:
                path: /health/live
                port: http
              periodSeconds: 60
              timeoutSeconds: 5
              failureThreshold: 5
            """;

        private const string StopWait = """
            lifecycle:
              preStop:
                sleep:
                  seconds: 15
            """;

        private const string StopTimeSetting = "terminationGracePeriodSeconds";

        // The address of the database check, which no file of the chart may name.
        private const string DatabaseCheckAddress = "/health/database";

        // The value of the node collector's address in each environment's values file.
        private const string NodeCollectorValue = "nodeCollectorEndpoint";

        // How a volume, a container or a setting in a list starts, with its name after it.
        private const string NameSetting = "- name: ";

        [Test]
        [Arguments("production")]
        [Arguments("staging")]
        [Arguments("qualityassurance")]
        public async Task Pod_RunsAsTheLimitedAppUserOnAReadOnlyDisk_WhenDeployed(string environment)
        {
            var values = ReadValuesFile(environment);

            await Assert.That(Block(values, "podSecurityContext")).IsEqualTo(PodSecurity.ReplaceLineEndings("\n"));
            await Assert.That(Block(values, "securityContext")).IsEqualTo(ContainerSecurity.ReplaceLineEndings("\n"));
        }

        // Memory is given in M (millions of bytes), the unit the rate card counts in: 500M is one
        // slot. Production sets aside a sixteenth of a processor core, 60m (the owner's A of 17 Dec
        // 2026). The test and staging areas, which the rate card does not bill (BILL-D4), book
        // less (the owner's ask of 1 Dec 2026).
        [Test]
        [Arguments("production", "60m", "500M", "1000M")]
        [Arguments("staging", "10m", "192M", "512M")]
        [Arguments("qualityassurance", "10m", "192M", "512M")]
        public async Task Pod_DeclaresItsSizesWithNoProcessorLimit_WhenDeployed(
            string environment,
            string processorRequest,
            string memoryRequest,
            string memoryLimit
        )
        {
            var values = ReadValuesFile(environment);

            await Assert
                .That(Block(values, "resources"))
                .IsEqualTo(
                    $"""
                    resources:
                      requests:
                        cpu: {processorRequest}
                        memory: {memoryRequest}
                      limits:
                        memory: {memoryLimit}
                    """.ReplaceLineEndings("\n")
                );
        }

        // Off until the app's owner switches it on, since every copy in production counts on the app's
        // bill. Its fewest copies are the copies the app runs with it off, so switching it on never
        // takes a copy away.
        [Test]
        [Arguments("production", 2)]
        [Arguments("staging", 1)]
        [Arguments("qualityassurance", 1)]
        public async Task Autoscaler_IsOffAndNeverBelowTheCopiesTheAppRuns_WhenDeployed(
            string environment,
            int copies
        )
        {
            var values = ReadValuesFile(environment);

            await Assert.That(values).Contains($"replicaCount: {copies}");
            await Assert
                .That(Block(values, "autoscaling"))
                .IsEqualTo(
                    $"""
                    autoscaling:
                      enabled: false
                      minReplicas: {copies}
                      maxReplicas: 4
                      targetCPUAverageValue: 150m
                    """.ReplaceLineEndings("\n")
                );
        }

        // The autoscaler's template reads every autoscaling setting in the values files, so none of
        // them is ignored.
        [Test]
        public async Task Autoscaler_ActsOnEverySettingTheValuesFilesGiveIt_WhenSwitchedOn()
        {
            var autoscaler = await File.ReadAllTextAsync(
                Path.Combine(RepositoryFolder(), "infrastructure", "Helm", "templates", "hpa.yaml")
            );

            var settings = Block(ReadValuesFile("production"), "autoscaling").Split('\n').Skip(1);

            foreach (var setting in settings)
            {
                await Assert.That(autoscaler).Contains($".Values.autoscaling.{setting.Trim().Split(':')[0]} }}}}");
            }
        }

        [Test]
        [Arguments("production")]
        [Arguments("staging")]
        [Arguments("qualityassurance")]
        public async Task VaultSecrets_AreMountedWhereTheAppReadsThem_WhenDeployed(string environment)
        {
            var values = ReadValuesFile(environment);

            await Assert.That(Program.SecretsFolder).IsEqualTo("/mnt/secrets-store");
            await Assert.That(Block(values, "volumeMounts")).Contains($"mountPath: {Program.SecretsFolder}");
        }

        // Kubernetes allows 63 characters in the name of a volume and of a container. The vault's
        // volume has a fixed name, as it only has to be unique in the app's own pod, and the
        // container's name is cut. The app here has 40 characters, and its app space too.
        [Test]
        [Arguments("production")]
        [Arguments("staging")]
        [Arguments("qualityassurance")]
        public async Task Names_FitWhatKubernetesAllows_WhenTheAppAndItsAppSpaceHaveLongNames(string environment)
        {
            const int LongestName = 63;

            var longAppName = $"{new string('a', 40)}-{new string('b', 40)}";

            var names = ReadValuesFile(environment)
                .Select(line => line.Trim().Replace("RepoUniqueNormalisedIdentifier", longAppName, StringComparison.Ordinal))
                .Where(line => line.StartsWith(NameSetting, StringComparison.Ordinal))
                .Select(line => line[NameSetting.Length..].Trim('"'))
                .ToArray();

            await Assert.That(names.Count(name => name == "keyvault-volume")).IsEqualTo(2);
            await Assert.That(string.Join(", ", names.Where(name => name.Length > LongestName))).IsEqualTo(string.Empty);
            await Assert.That(ReadContainerNames()).Contains("{{ .Chart.Name | trunc 63 | trimSuffix \"-\" }}");
        }

        // The health test runs once a minute, and the cluster checks its result at two speeds: a
        // copy is out of traffic after two failed checks and restarted after five, about 5 minutes,
        // and an answer that takes over 5 seconds counts as failed.
        [Test]
        [Arguments("startupProbe", StartupCheck)]
        [Arguments("readinessProbe", ReadinessCheck)]
        [Arguments("livenessProbe", LivenessCheck)]
        public async Task Cluster_ChecksEachHealthAddressAtItsOwnPace_WhenDeployed(string check, string settings)
        {
            await Assert
                .That(Block(ReadAppContainer(), check))
                .IsEqualTo(settings.ReplaceLineEndings("\n"));
        }

        // The pod carries no key to the cluster's own API: the app never calls it, and the vault is
        // read with the node's own identity, not with that key.
        [Test]
        public async Task Pod_CarriesNoKeyToTheClusterApi_WhenDeployed()
        {
            await Assert.That(ReadPodSettings()).Contains("automountServiceAccountToken: false");
        }

        // A pod that leaves, when the app is updated or scaled in, waits 15 seconds before the app is
        // told to stop, so the front door stops sending to it first. The app then has up to 100
        // seconds to finish the calls it holds, where .NET's default is 30, and the pod has 120 in
        // all before Kubernetes stops it outright (the owner's A of 19 Dec 2026).
        [Test]
        public async Task Pod_WaitsAndFinishesItsCallsBeforeItStops_WhenItLeaves()
        {
            var deployment = File.ReadAllLines(
                Path.Combine(RepositoryFolder(), "infrastructure", "Helm", "templates", "deployment.yaml")
            );

            var appContainer = ReadAppContainer();

            var drainSetting = Array.IndexOf(appContainer, "  - name: DOTNET_SHUTDOWNTIMEOUTSECONDS");

            await Assert.That(ReadPodSettings()).Contains($"{StopTimeSetting}: 120");
            await Assert.That(deployment.Count(line => line.TrimStart().StartsWith($"{StopTimeSetting}:", StringComparison.Ordinal))).IsEqualTo(1);
            await Assert.That(Block(appContainer, "lifecycle")).IsEqualTo(StopWait.ReplaceLineEndings("\n"));
            await Assert.That(drainSetting).IsGreaterThanOrEqualTo(0);
            await Assert.That(appContainer[drainSetting + 1]).IsEqualTo("    value: \"100\"");
        }

        // Pellerex's switch job asks the database check, never the cluster, so a database that is
        // down never takes the app out of traffic or restarts it. Every file of the chart is read,
        // its templates and each environment's values, so a check added anywhere is found.
        [Test]
        public async Task Chart_NeverNamesTheDatabaseCheck_InAnyOfItsFiles()
        {
            var chartFiles = Directory.GetFiles(
                Path.Combine(RepositoryFolder(), "infrastructure", "Helm"),
                "*",
                SearchOption.AllDirectories
            );

            var filesNamingIt = chartFiles
                .Where(file => File.ReadAllText(file).Contains(DatabaseCheckAddress, StringComparison.Ordinal))
                .Select(Path.GetFileName);

            await Assert.That(chartFiles.Length).IsGreaterThan(0);
            await Assert.That(string.Join(", ", filesNamingIt)).IsEqualTo(string.Empty);
        }

        // The node collector's address is empty in every environment today, so the pod gets no
        // address and the app sends no OTLP. The address that turns it on for an AWS shard comes
        // with the templates' AWS values.
        [Test]
        [Arguments("production")]
        [Arguments("staging")]
        [Arguments("qualityassurance")]
        public async Task NodeCollectorAddress_IsEmptySoTheAppSendsNoTraces_WhenDeployed(string environment)
        {
            var values = ReadValuesFile(environment);

            await Assert.That(values.Count(line => line == $"{NodeCollectorValue}: \"\"")).IsEqualTo(1);
        }

        // The deployment writes the address into the pod from that one value, under the name the app
        // reads, and only when the value is set: an empty value leaves the setting out of the pod.
        [Test]
        public async Task Pod_GetsTheNodeCollectorAddressOnlyWhenTheShardNamesOne_WhenDeployed()
        {
            var appContainer = ReadAppContainer();

            var condition = Array.IndexOf(appContainer, $"  {{{{- with .Values.{NodeCollectorValue} }}}}");

            var conditionEnd = Array.FindIndex(appContainer, Math.Max(condition, 0), line => line == "  {{- end }}");

            var setting = Array.IndexOf(appContainer, $"  - name: {Startup.NodeCollectorEndpointSetting}");

            await Assert.That(condition).IsGreaterThanOrEqualTo(0);
            await Assert.That(setting).IsGreaterThan(condition);
            await Assert.That(setting).IsLessThan(conditionEnd);
            await Assert.That(appContainer[setting + 1]).IsEqualTo("    value: {{ . | quote }}");
            await Assert.That(appContainer.Count(line => line.Contains(Startup.NodeCollectorEndpointSetting, StringComparison.Ordinal))).IsEqualTo(1);
        }

        [Test]
        public async Task Image_RunsAsTheBaseImageAppUser_WhenTheContainerStarts()
        {
            var dockerfile = File.ReadAllText(Path.Combine(RepositoryFolder(), Dockerfile));

            var finalStage = dockerfile[dockerfile.LastIndexOf(StageStart, StringComparison.Ordinal)..];

            var userLine = finalStage.IndexOf(ImageUserLine, StringComparison.Ordinal);

            await Assert.That(userLine).IsGreaterThan(finalStage.IndexOf(CopyStep, StringComparison.Ordinal));
            await Assert.That(userLine).IsLessThan(finalStage.IndexOf(EntryPointStep, StringComparison.Ordinal));
        }

        // The setup fills the mark in with the app's own name, hyphens kept, so no two apps of an app
        // space are installed under one name.
        [Test]
        public async Task App_IsInstalledUnderANameOfItsOwn_WhenReleasedToEachEnvironment()
        {
            const string InstalledName = "helm_release_name: \"<managed-service-name>-app\"";

            var installedNames = File.ReadAllLines(
                    Path.Combine(RepositoryFolder(), ".github", "workflows", "cd.yaml")
                )
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("helm_release_name", StringComparison.Ordinal));

            await Assert
                .That(string.Join("\n", installedNames))
                .IsEqualTo(string.Join("\n", Enumerable.Repeat(InstalledName, 3)));
        }

        private static string[] ReadValuesFile(string environment)
        {
            return File.ReadAllLines(
                Path.Combine(RepositoryFolder(), "infrastructure", "Helm", $"values.{environment}.yaml")
            );
        }

        // The settings of the app's container in the deployment template, moved to the left edge so
        // that each one reads as a top-level setting.
        private static string[] ReadAppContainer()
        {
            const string ContainerIndent = "          ";

            return File.ReadAllLines(
                    Path.Combine(RepositoryFolder(), "infrastructure", "Helm", "templates", "deployment.yaml")
                )
                .Where(line => line.StartsWith(ContainerIndent, StringComparison.Ordinal))
                .Select(line => line[ContainerIndent.Length..])
                .ToArray();
        }

        // The names of the pod's containers in the deployment template.
        private static string[] ReadContainerNames()
        {
            const string ContainerStart = $"        {NameSetting}";

            return File.ReadAllLines(
                    Path.Combine(RepositoryFolder(), "infrastructure", "Helm", "templates", "deployment.yaml")
                )
                .Where(line => line.StartsWith(ContainerStart, StringComparison.Ordinal))
                .Select(line => line[ContainerStart.Length..])
                .ToArray();
        }

        // The settings one level under the pod's spec in the deployment template, moved to the left
        // edge: the lines indented exactly as the pod's own settings are.
        private static string[] ReadPodSettings()
        {
            const string PodIndent = "      ";

            return File.ReadAllLines(
                    Path.Combine(RepositoryFolder(), "infrastructure", "Helm", "templates", "deployment.yaml")
                )
                .Where(line => line.StartsWith(PodIndent, StringComparison.Ordinal))
                .Select(line => line[PodIndent.Length..])
                .Where(line => line.Length > 0 && line[0] != ' ')
                .ToArray();
        }

        // A top-level setting with everything indented under it, up to the next top-level setting,
        // one line per setting. The expected blocks are written in this file, whose lines may end
        // either way, so they are compared with the same line ends.
        private static string Block(string[] values, string setting)
        {
            var lines = values
                .SkipWhile(line => line != $"{setting}:")
                .TakeWhile((line, index) => index == 0 || line.Length == 0 || line[0] == ' ' || line[0] == '#')
                .Where(line => line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'));

            return string.Join("\n", lines);
        }

        // The tests run from their build folder inside the repository, here and in the Dockerfile's
        // unit-tests stage, which copies in the whole repository.
        private static string RepositoryFolder()
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);

            while (folder.IsFull() && !Directory.Exists(Path.Combine(folder.FullName, "infrastructure", "Helm")))
            {
                folder = folder.Parent;
            }

            if (folder.IsEmpty())
            {
                throw new DirectoryNotFoundException("No folder above the tests holds infrastructure/Helm.");
            }

            return folder.FullName;
        }
    }
}
