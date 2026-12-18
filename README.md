# Blackbird.io Intento

Blackbird is the new automation backbone for the language technology industry. Blackbird provides enterprise-scale automation and orchestration with a simple no-code/low-code platform. Blackbird enables ambitious organizations to identify, vet and automate as many processes as possible. Not just localization workflows, but any business and IT process. This repository represents an application that is deployable on Blackbird and usable inside the workflow editor.

## Introduction

<!-- begin docs -->

The Intento app enables Blackbird workflows to use Intento for machine translation, translation quality review, OCR, text intelligence, and usage analytics.

### Translation

- **Translate text**: Translates text from one language to another.
- **Translate**: Translates files using one of two strategies: `blackbird` for interoperable translation workflows and `intento` for native document translation.
  Native Intento strategy supports:
  `TXT`, `HTML`, `HTM`, `XML`, `SRT`, `ICU`, `PDF`, `DOCX`, `XLSX`, `PPTX`, `PNG`, `JPG`, `JPEG`, `BMP`, and `ZIP`.
  When a file format is not supported by the native Intento strategy, the app automatically falls back to the `blackbird` strategy.
  For XLIFF/XLF files, the app uses native Intento only when the file can be mapped to `xliff-2.0`; otherwise it falls back to `blackbird`.

### Review

- **Review text**: Review translation quality for source and target text using IntentoQA.
- **Review**: Review translation quality using IntentoLQA for bilingual files, marks segments above the threshold as final, and returns the reviewed file together with summary metrics.
- **Review with Intento LQA**: Reviews a bilingual file with IntentoLQA and waits until every segment is evaluated. Marks segments that meet the threshold as final and returns the reviewed file together with summary metrics. For large files use the background version.
- **Review in background with Intento LQA**: Submits every segment of a bilingual file to IntentoLQA and returns right away with the operation IDs. Use the event below to know when the review is done.
- **Download background review results**: Writes the results of a finished background review back to the file and returns the reviewed file together with summary metrics.

The Intento LQA actions use the dedicated IntentoLQA API: every segment is sent to Intento in its own request, so no LQA action IDs, storage or search keys are needed. They work with the connection's API token and **Region** (US or EU, the region of your Intento account). The Region must be selected in the connection; connections created before this setting existed need to be edited to select it. The optional **IntentoLQA workflow ID** input selects a custom LQA workflow that Intento set up for you; leave it empty to use Intento's standard LQA.

Note that **Review text** and **Review** keep using the previous evaluation endpoint.

### Event

- **On background review with Intento LQA finished**: Triggered when all provided IntentoLQA operation IDs have finished.

### Usage

- **Get usage statistics**: Retrieves aggregated usage statistics from Intento for either Intento usage or provider usage endpoints.

### Glossaries

- **Search glossaries**: Returns the Intento glossaries available to the connected account.
- **Create or update glossary**: Creates a bilingual glossary or merges terms into an existing bilingual glossary from a Blackbird interoperable TBX file. Source and target languages are required; for multilingual files, only terms containing the selected language pair are imported. This action creates draft changes and does not publish them automatically.
- **Download glossary**: Downloads published or draft Intento glossary terms as a Blackbird interoperable TBX file.

The current create or update behavior is an upsert: terms present in the input TBX are added or updated, while terms omitted from the file are not deleted.
Because Intento terms do not contain locale metadata, each Intento glossary managed by this action must contain exactly one language pair. Run the action separately for every target language.

## Feedback

Do you want to use this app or do you have feedback on our implementation? Reach out to us using the [established channels](https://www.blackbird.io/) or create an issue.

<!-- end docs -->
