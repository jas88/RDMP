# Tests of JSON serialization

The tests are in `Rdmp.Core.Tests/Curation/JsonSerializationTests/`. See
[JSON serialization of RDMP objects](./SYSTEM_TEXT_JSON_MIGRATION.md) for what is serialized and the format.

| Test class | Needs a database | Covers |
|------------|------------------|--------|
| `NewtonsoftFixtureCompatibilityTests` | No | Share definition files, an ANO plan, a dictionary with object keys and pointers to database objects that were written by Newtonsoft.Json in the last commit that used it: that they are read, that share definitions import, and that the same objects are written the same way today |
| `DictionaryAsArrayConverterTests` | No | Dictionaries: round trips with string, number, date, Guid and attribute keys, nested dictionaries, the written format, both formats that are read, and malformed entries |
| `SystemTextJsonSerializationTests` | Yes | Pointers to database objects, classes without a default constructor, `IPickAnyConstructorFinishedCallback`, dictionaries and object graphs |
| `SystemTextJsonEdgeCaseTests` | Yes | Invalid JSON, missing and invalid pointers, type mismatches, large and deeply nested data, special characters |

`GatherAndShareTests` and `GatherAndShareDatabaseTests` in `Rdmp.Core.Tests/Curation/ImportTests/` export and import
objects through JSON.

```bash
# the tests that need no database
dotnet test Rdmp.Core.Tests --filter "FullyQualifiedName~JsonSerializationTests&TestCategory!=Database"
```

## Gaps

- Nothing runs a 9.0.1 reader against what is written today. `NewtonsoftFixtureCompatibilityTests` checks instead that what is written is the document that Newtonsoft.Json wrote
- The files in `NewtonsoftFixtures` were written from an in memory repository. No share definition file from a production database is tested
- A share definition of an object with a `TimeSpan` property (the ChunkPeriod of a [CacheProgress]) is not tested

[CacheProgress]: ../Documentation/CodeTutorials/Glossary.md#CacheProgress
