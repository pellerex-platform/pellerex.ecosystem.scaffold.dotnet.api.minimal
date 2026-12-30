# .NET API Scaffold: Minimal Cloud-native API
*By [Pellerex.com](https://pellerex.com)*

A production-ready, minimal .NET API template with Docker containerization, health monitoring, logging, and secret management built-in.

## Features

- 🐳 **Docker Ready** - Containerized with multi-stage builds
- 🔍 **Health Checks** - Live, ready, and startup endpoints
- 📊 **Monitoring** - Structured logging with Application Insights
- 🔐 **Secret Management** - User secrets integration
- 📚 **API Documentation** - Swagger/OpenAPI built-in
- 🌐 **Website List & Compression** - Only the websites you list may call the API from a browser (none by default)
- ✅ **Validation** - FluentValidation integration

*Made with ❤️ by [Pellerex.com](https://pellerex.com)*

## 🚀 Quick Start

### 1. **First Time Setup**
```bash
./start/setup-secrets.sh
```
- Creates user secrets directory
- Sets up default database connection string
- **Run this once** when setting up the project

### 2. **Local Development** (Recommended)
```bash
./start/run-local.sh
```
- Runs with `dotnet watch` for hot reload
- Uses user secrets for configuration
- **Fastest for development**

### 3. **Docker Testing**
```bash
./start/run-docker.sh
```
- Builds Docker image
- Runs container with volume-mounted secrets
- **Tests containerized deployment**

## 🔐 Secrets Management

**User Secrets Location:**
```
~/.microsoft/usersecrets/<marketplace-product-id>/secrets.json
```

### 📝 **Important: Database Host Configuration**

**For Local Development:**
```json
{
  "DbConnectionString": "Server=.;Database=MinimalDev;Trusted_Connection=true;MultipleActiveResultSets=true;TrustServerCertificate=true;"
}
```

**For Docker:**
```json
{
  "DbConnectionString": "Server=host.docker.internal;Database=MinimalDev;Trusted_Connection=true;MultipleActiveResultSets=true;TrustServerCertificate=true;"
}
```

💡 **Note:** Change `Server=.` to `Server=host.docker.internal` when running in Docker to connect to your local database from the container.

## 🛡️ Safe Defaults

- The image runs as its own limited user, `app` (uid 1654), and the chart runs it on a read-only disk. The app can write only to `/tmp` and `/var/log/app`.
- `AllowedOrigins` in `api/appsettings.json` is a comma-separated list of websites, empty by default, so the API sends no origin header. List a website there, or in an environment's own file, only when a browser page on it calls the API directly.
- Every reply carries `Cache-Control: no-store`, so no browser or proxy keeps a copy.
- Deployed, the API reads its secrets from `/mnt/secrets-store`, one file per secret, and writes its log files to `/var/log/app`.

## 🎯 Available Endpoints

- **Local Development:** http://localhost:8890
- **Docker:** http://localhost:8890
- **Swagger:** `/swagger`, on the developer's own computer only
- **Health Checks:** `/health/live`, `/health/ready`, `/health/startup`
- **Database Check:** `/health/database`, which Pellerex's switch job asks before it moves the app's traffic to this copy. It runs one read-only query, `SELECT 1`, on the database the connection string names, within 5 seconds, and answers `{"database": "reached"}` (200), `{"database": "not-reached"}` (503) or, with no connection string, `{"database": "none"}` (200). It is not one of the health checks, so a database that is down never restarts the app or takes it out of traffic. The app checks no caller: only that job is meant to ask it, and keeping every other caller out is the job of Pellerex's front door, not the app's.

## Unit Tests

`unit-tests/` holds the app's unit tests, written with TUnit like the acceptance tests. They start the app in memory, with no database, network or container; run them with `dotnet run --project unit-tests/RepoUniquePascalIdentifier.UnitTests.csproj`. Every build runs them in the Dockerfile's `unit-tests` stage before it builds the image, keeps their results and line coverage as the `test-coverage` artifact, which Pellerex reads for the app's Test Coverage tab, and stops when a test fails.

## Acceptance Tests

`acceptance-tests/` holds the app's acceptance tests: black-box tests that call the running app over HTTP, as any client does, and never load its code.

- **The machinery is one package.** `Pellerex.Testing`, Pellerex's testing library for .NET, holds in its acceptance part the client the tests call the app with, set-up and tear-down, the checks every run makes, and the adapter that writes the result file. `AcceptanceTests/AcceptanceTests.csproj` pins its version, so moving to a new version changes that one number. A test file takes it with `using Pellerex.Testing.Acceptance.Run;` and `using static Pellerex.Testing.Acceptance.AppClient.AcceptanceConstants;`. The package's code and its own tests live in the `pellerex.ecosystem.sdk.testing.dotnet` repository.
- **Every test has a type.** Mark it `[Property(TestTypes.PropertyName, TestTypes.Release)]`, `[Property(TestTypes.PropertyName, TestTypes.Acceptance)]`, or both. Release tests are the only ones that ever run against a deployed copy, so they must be safe on live: light, and touching only data they create. Acceptance tests run only against a local copy. A test with no type makes the run an error.
- **Every test has a name of its own.** The result file keeps a test by its name alone, so two tests with one name, even in different classes, make the run an error.
- **Run a set** against a running copy of the app:
  ```bash
  acceptance-tests/run.sh --type Acceptance --target http://localhost:<port-number> --out result.json
  ```
  It ends with 0 when every test passed, 1 when a test failed, and 2 when the run itself broke. The result file holds every test with every request it sent and every response it got, with secrets taken out. It restores the pack's packages first, since the adapter comes in the package; when they cannot be restored, the run ends with 2 and the restore's errors, and no result file.
- **Call the app** with `TestRun.Client()`, using paths without a leading slash, such as `v1/hello`. When the run has a credential, a folder of files named in `ACCEPTANCE_TESTS_CREDENTIALS`, the client sends it.
- **Set-up and tear-down.** Name each record a test creates with `TestData.Name("kind")`, create it through the app's API, and register how to remove it with `TestData.RemoveAfterTest(name, client => client.DeleteAsync(...))`. Tear-down removes it after the test, even when the test fails. A record it could not remove fails the test, and the run's result names it, so it can be found by the run's id and removed by hand.
- **Examples** are in `acceptance-tests/AcceptanceTests/Examples`: one Release test, one Acceptance test, and one of both.
- **`standup.yaml`** tells the stand-up tool how to start this app in a container for a local run.
- **Every pull request runs the Acceptance set.** On GitHub `.github/workflows/pr.yaml` does it, as the check named Acceptance tests; on Azure DevOps the app's build pipeline does it for a build a pull request started, with the steps in `infrastructure/azure-pull-request-checks.yml`. Either way the app's image is built, stood up on the build machine with the stand-up tool, and tested; the result file is kept as the `acceptance-tests` artifact, which Pellerex reads; and a failed or broken run stops the merge. The check's last step names each test that failed, with what was expected and what came.

## 📋 What's Included

### 🏗️ Architecture
- **Minimal API Structure**: Streamlined `api/` folder with essential components
- **Docker**: Multi-stage build with health checks
- **Swagger**: API documentation at `/swagger`, on the developer's own computer only
- **Health Checks**: `/health/live`, `/health/ready`, `/health/startup`
- **Database Check**: `/health/database`, whether the app reaches its database, in one word

### � Features
- CORS configuration and response compression
- Request validation with FluentValidation  
- API versioning and secret management
- Application Insights integration
- Automated logging and exception handling
- User secrets for development
- **User Secrets** - Development-time secret management
- **Environment Variables** - Runtime configuration
- **appsettings.json** - Settings every environment shares; appsettings.Production.json, appsettings.Staging.json and appsettings.QualityAssurance.json hold each environment's own

### 🔍 **Observability**
- **Serilog** - Structured logging
- **Application Insights** - Cloud monitoring integration
- **Request Tracing** - Automatic HTTP request logging
- **Collector** - On AWS, traces and log lines go to the collector named in `nodeCollectorEndpoint` (`infrastructure/Helm`); empty, none are sent

## About Pellerex.com

![Pellerex.com](https://pellerex.com/favicon.ico)

This scaffold is part of the **Pellerex Cloud-Native Platform** — an enterprise-grade system designed to help teams deliver secure, compliant, and production-ready applications at speed.

Pellerex combines a **self-service Internal Developer Platform (IDP)** with a **governance-driven PaaS engine**, giving you everything you need to build, ship, and run software confidently.

### What Pellerex Offers
- ⚡ **Faster Delivery** — Ship APIs, apps, and infrastructure in minutes, not weeks.  
- 🛡️ **Enterprise Security & Compliance** — Identity-aware routing, audit logging, policy enforcement, and zero-trust by design.  
- 🔐 **Secrets & Data** — Automated provisioning of databases and secure storage in Key Vaults.  
- 🔍 **Observability Built-In** — Logs, metrics, and health checks integrated with Application Insights.  
- 🌍 **Multi-Cloud Ready** — Deploy seamlessly across Azure, AWS, and Kubernetes.  
- 🧩 **Extensible by Design** — Scaffolds, CI/CD pipelines, and plugins for .NET, Node.js, Python, and more.  

Pellerex enables enterprises to **balance speed with governance**, ensuring that developers can move fast while organizations stay compliant and secure.

**Ship it in minutes. Feel the impact.**  
Learn more at [**pellerex.com**](https://pellerex.com).
