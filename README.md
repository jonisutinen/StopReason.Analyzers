# StopReason.Analyzers

This line compiles, passes review and never matches:

```csharp
if (response.StopReason?.ToString() == "max_tokens")
```

In the official Anthropic C# SDK, `StopReason` is an `ApiEnum<string, StopReason>`, and `ToString()` returns its JSON
text, quotation marks included: `"max_tokens"` with the quotes, not `max_tokens`. The check for a cut-off answer is
always false, the half-finished answer goes to the user, and nothing is logged. I shipped this bug. These Roslyn
analyzers turn it, and two mistakes next to it, into build warnings.

![The compiler pointing at the comparison](naytto/warning.png)

Try it, no API key needed: `dotnet build samples/SilentTruncation` prints the warning above (.NET 10 SDK).
[20-second recording](naytto/silent-truncation.mp4).

## Rules

| Rule | Severity | Reports | Fix |
|---|---|---|---|
| SRA001 | Warning | `ApiEnum.ToString()` compared with a plain string: `==`, `!=`, `is`, `switch`, `string.Equals`, directly or through a local variable | Replaces `ToString()` with `Raw()` |
| SRA002 | Warning | A message from the SDK whose `Content` is read while its `StopReason` never is | None |
| SRA003 | Info | Structured output where only some bad stop reasons are rejected and `end_turn` is never required | None |

**SRA001** covers every string enum in the SDK, not only `StopReason`. The fix is `Raw()` rather than `==` because it
has the same type as `ToString()`, so one rewrite is right in a pattern or a `switch` too. No fix is offered when the
text sits in a local variable: the other uses of that variable would change with it.

**SRA002** matters because `max_tokens` and `refusal` arrive as HTTP 200. Nothing throws.

**SRA003** follows [Anthropic's guidance](https://platform.claude.com/docs/en/build-with-claude/structured-outputs/troubleshooting):
"Parse JSON output only when `stop_reason` is `end_turn`". A deny-list is right on the day it is written.
`schema_enforcement_failed`, which models later than Claude 5.5 can return, passes every list that predates it. It is
not a member of the SDK's enum in 13.17.0, so a `switch` over the enum does not show the gap either.

SRA002 and SRA003 have no code fix. Whether to retry, raise the limit or give up depends on the application.

## What it finds

**My own applications.** Eleven private repositories that use the SDK, built with the analyzers attached from the
outside. Every finding was read by hand.

| Versions | Findings | Correct | Wrong | Known misses |
|---|---|---|---|---|
| Eleven repositories today | 3 (two SRA002, one SRA003) | 3 | 0 | 1 |
| Six of them just before their stop reason handling was repaired | 5, in four repositories (one SRA001, two SRA002, two SRA003) | 5 | 0 | 2 |

Two of today's three findings were real defects, now with a test and a pull request each. One application logged a
cut-off answer as invalid JSON. One benchmark counted a cut-off answer as the model getting every field wrong and
reported zero errors. The third accepts unlisted stop reasons, but its parser rejects the broken JSON right after, so
nothing goes wrong today. That is why SRA003 is a suggestion.

The bug in the opening line is the SRA001 finding. Another application had the same comparison, but it was corrected
before the first commit, so there is no version to test. Putting it back into that code gives three SRA001 warnings.

**Public code.** 309 C# files from 216 public repositories, found with GitHub code search and analysed one file at a time without
building them. 209 of them handle a response.

| Rule | Findings | Repositories | Wrong after reading |
|---|---|---|---|
| SRA001 | 16 | 7 | 0 |
| SRA002 | 38 | 25 | 0 |
| SRA003 | 9 | 9 | 0 |

These counts say nothing about how common the mistakes are: the searches looked for code that touches stop reasons.
"Wrong" means that the code does not do what the rule says it does. I did not check what each finding leads to in the
application around it, and the SRA002 findings include demos and samples where a cut-off answer hardly matters.

## What it misses

The rules look at one method at a time and stay quiet when they cannot know.

- `Map(response.StopReason?.ToString())`, with the comparison inside `Map`. This is the most common miss in the public files.
- A stop reason copied into the application's own response type and compared there. Two of my own applications do this.
- A message received as a parameter, or passed on to another method: the check may be on the other side.
- A stop reason that is only logged. For SRA002 that counts as having looked at it.
- Raw stream events. A stream collected with `Aggregate()` is covered.

## Use

There is no NuGet package. To scan a repository without changing it:

```bash
scripts/scan.sh path/to/repo
```

It builds every project that uses the SDK, directly or through a project reference, and prints the findings. It fails
if the compiler log does not prove that the analyzers were loaded, because "no findings" and "never ran" look the same
in build output.

To see and fix findings in place:

```bash
dotnet publish src/StopReason.Analyzers.CodeFixes -c Release -o artifacts/analyzers
export CustomAfterMicrosoftCommonTargets="$PWD/scripts/attach.targets"
cd path/to/repo
dotnet build --no-incremental
dotnet format analyzers --diagnostics SRA001
```

The analyzers target Roslyn 4.8, the compiler in the .NET 8 SDK. I have run them only with the .NET 10 SDK.

## Tests

```bash
dotnet test
```

61 tests. The snippets compile against the real `Anthropic` package, versions 13.12.0 and 13.17.0, not a stub. One test pins
the SDK behaviour SRA001 rests on, so if `ToString()` changes in a later version, that test fails.

I broke the rules on purpose in 17 ways. The tests caught 16. The survivor matches the response type by name instead
of by symbol, and changes nothing because the call it came from must also belong to the SDK.

The sample gives the same warning and the same wrong answer with 13.25.0, the newest version on 24 December 2026.

## Related work

Checked in December 2026. I found no other analyzer that checks stop reasons, in C# or elsewhere, which is not proof that none exists.

- [BinkyLabs.OpenAI.Analyzers](https://www.nuget.org/packages/BinkyLabs.OpenAI.Analyzers/): two rules about system messages in the OpenAI .NET SDK.
- [Kernelward](https://www.nuget.org/packages/Kernelward/): a command-line tool that flags Semantic Kernel and OpenAI calls without a token limit or cancellation token.
- SpecDetect4LLM ([paper](https://arxiv.org/abs/2605.22976)): nine LLM code smells, evaluated on Python code. None of the nine concerns stop reasons.

## How this was built

Built with Claude Code, under my direction. MIT licensed.
