# AgitpropScraper — Developer Documentation

Internal developer documentation for the **AgitpropScraper** project: a distributed
news-article scraping and named-entity analytics platform built on .NET 10, Aspire 13,
PGMQ/PostgreSQL, PuppeteerSharp, and an in-process .NET Hungarian
NLP model using ONNX Runtime.

## Table of Contents

| Document | Purpose |
|----------|---------|
| [requirements.md](requirements.md) | Functional and non-functional requirements. |
| [architecture.md](architecture.md) | System overview, component map, runtime topology. |
| [pipelines.md](pipelines.md) | End-to-end sequence diagrams for every pipeline. |
| [development.md](development.md) | Build, test, and local development setup. |
| [deployment.md](deployment.md) | Aspire orchestration, Docker, CI/CD, GHCR publishing. |
| [bring-up.md](bring-up.md) | Step-by-step checklist for the first production deployment. |
| [ner-evaluation.md](ner-evaluation.md) | NER corpus, annotation rules, baseline and benchmark tool. |
| [components/](components/) | Runtime and shared-library component pages. |

## Component Pages

- [AppHost](components/01-apphost.md) — full distributed application.
- [Core](components/02-core.md) — shared models, enums, and interfaces.
- [Infrastructure](components/03-infrastructure.md) — spiders, HTTP loaders, proxy pool.
- [Infrastructure.Puppeteer](components/04-infrastructure-puppeteer.md) — PuppeteerSharp browser loaders.
- [Sinks.Newsfeed](components/05-sinks-newsfeed.md) — site-specific parsers, paginators, EF Core sink.
- [Scraper.Consumer](components/06-scraper-consumer.md) — PostgreSQL queue worker that runs the spider.
- [Scraper.RssFeedReader](components/07-scraper-rssfeedreader.md) — RSS-to-queue producer.
- [Scraper.NLPService](components/08-scraper-nlpservice.md) — in-process .NET / ONNX Hungarian NER library.
- [Web](components/10-web-client.md) — Blazor Server dashboard that queries PostgreSQL directly.
- [CLI](components/11-cli.md) — `dotnet` operator tool.
- [ServiceDefaults](components/12-service-defaults.md) — shared OpenTelemetry/health/resilience config.

The four test projects (`Agitprop.Testing.AppHost`, `Agitprop.Sinks.Newsfeed_Test`,
`Agitprop.UnitTests`, and `Agitprop.IntegrationTests`) are listed in
[architecture.md](architecture.md).

## Quick Start

```bash
# Start the entire distributed app through Aspire
aspire start --apphost Agitprop.AppHost/Agitprop.AppHost.csproj
```

For full instructions see [development.md](development.md).
