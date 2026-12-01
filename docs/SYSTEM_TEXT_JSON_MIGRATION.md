# JSON serialization of RDMP objects

RDMP serializes with System.Text.Json. It used Newtonsoft.Json up to version 9.0.1; the move was made in December 2025
and the Newtonsoft.Json package and the classes that used it were removed in 9.0.2. This page describes the result.

## What is serialized

| Written by | Read by | Content |
|------------|---------|---------|
| `ExecuteCommandExportObjectsToFile` (share definition files, `.sd`) | `ShareManager.ImportSharedObject` | A list of `ShareDefinition` |
| `RemotePushingService` | The remote RDMP | A list of `ShareDefinition` |
| `ForwardEngineerANOCatalogueUI` (save and load plan) | The same | A `ForwardEngineerANOCataloguePlanManager` |

All of them call `JsonConvertExtensions`, which calls `JsonSerializerExtensions` in
`Rdmp.Core/Curation/Data/Serialization/SystemTextJson/`. The converters are in the same directory:

- `DatabaseEntityJsonConverter` writes an object that is stored in a platform database as a pointer to it and reads the pointer by fetching the object
- `PickAnyConstructorJsonConverter` reads classes that have no default constructor and calls `IPickAnyConstructorFinishedCallback.AfterConstruction`
- `DictionaryAsArrayConverterFactory` writes dictionaries as arrays so that their keys can be objects
- `TypeJsonConverterFactory`, `AttributeJsonConverterFactory` and `ObjectJsonConverter` handle `Type`, attributes (the keys of `ShareDefinition.RelationshipProperties`) and values that are declared as `object`

## The format is the one Newtonsoft.Json wrote

Other RDMP installations run 9.0.1 or earlier, so what is written has to be readable by Newtonsoft.Json as those versions
configured it, and what they wrote has to be readable here. Do not change any of the following without checking both
directions against a 9.0.1 build:

- A dictionary is an array with one object per entry: `[{"Key":key,"Value":value}]`. Reading also accepts `[[key,value]]`, which development builds wrote between December 2025 and the 9.0.2 release and which no release ever wrote
- A pointer to a database object is an object with the single property `PersistenceString`. 9.0.1 rejects a pointer that has any other property
- In an ANO plan `Plans` comes before the [Catalogue]. 9.0.1 fails to read a plan in which it comes after
- A `Type` is its assembly qualified name
- Enums are numbers

Known differences that do not affect a reader: the order of the other properties, how characters in strings are escaped
(System.Text.Json writes `\u0022`, `\u0026` and `\u00E9` where Newtonsoft wrote `\"`, `&` and `é`), and the `TypeId` property of an attribute, which
Newtonsoft wrote and nothing read.

One difference in what is read: a value declared as `object` that holds a date (such as a date in
`ShareDefinition.Properties`) is read as a string where Newtonsoft read a `DateTime`. The import converts it.

## Tests

`Rdmp.Core.Tests/Curation/JsonSerializationTests/`:

- `NewtonsoftFixtureCompatibilityTests` reads the files in `NewtonsoftFixtures`, which were written by the last commit that used Newtonsoft.Json (with Newtonsoft.Json 13.0.4), and checks that the same objects are written the same way today. Its class comment says how the files were made
- `DictionaryAsArrayConverterTests` covers the dictionary format: what is written, the forms that are read and the errors
- `SystemTextJsonSerializationTests` and `SystemTextJsonEdgeCaseTests` cover the converters against a database

There is no automated test that runs a 9.0.1 reader. That direction was checked by hand when the format was restored, by
giving files written by this code to a build of the last Newtonsoft commit.

## Native AOT

`PickAnyConstructorJsonConverter`, `DictionaryAsArrayConverterFactory` and `AttributeJsonConverterFactory` use
`MakeGenericType` and reflection over properties, so serialization is not yet trim or AOT safe.
`RdmpJsonSerializerContext` is the start of a source generated context.

[Catalogue]: ../Documentation/CodeTutorials/Glossary.md#Catalogue
