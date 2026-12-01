// Copyright (c) The University of Dundee 2018-2025
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Rdmp.Core.Curation.ANOEngineering;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.DataLoad;
using Rdmp.Core.Curation.Data.ImportExport;
using Rdmp.Core.Curation.Data.Serialization;
using Rdmp.Core.MapsDirectlyToDatabaseTable.Attributes;
using Rdmp.Core.Repositories;
using Tests.Common;

namespace Rdmp.Core.Tests.Curation.JsonSerializationTests;

/// <summary>
/// Reads files that RDMP wrote with Newtonsoft.Json, through the code that reads them today (System.Text.Json).  RDMP 9.0.1 and
/// earlier wrote share definition files (.sd) and ANO plans with Newtonsoft.Json, and other installations still do, so these
/// files have to stay readable.
///
/// <para>Provenance of the files in the NewtonsoftFixtures directory: they were not written by hand.  They were generated from
/// commit 9120ac3df, the last commit before JsonConvertExtensions was moved to System.Text.Json, built with Newtonsoft.Json
/// 13.0.4.  A test added to that tree for the purpose (it is not kept) made the objects in the in memory repository and wrote
/// them with the code of that commit: JsonConvertExtensions.SerializeObject, which then called Newtonsoft with its own
/// converter for database objects, a contract resolver that wrote every dictionary as an array and no type names.  The
/// exceptions are DatabaseEntityPointer.json and DatabaseEntityNullPointer.json, which were written as the Newtonsoft test of
/// the time wrote them, by Newtonsoft directly with the converter for database objects and the one that picks a constructor.
/// The .sd files are the output of Gatherer.GatherDependencies(...).ToShareDefinitionWithChildren(...), which is what
/// ExecuteCommandExportObjectsToFile writes.  The files are checked in exactly as they were written.</para>
///
/// <para>The files that hold pointers to objects (ANOPlan.json and the DatabaseEntityPointer files) name those objects by ID, so
/// the tests that read them create the same objects in the same order in an empty repository and check the IDs first.</para>
/// </summary>
public class NewtonsoftFixtureCompatibilityTests : UnitTests
{
    private static readonly Guid CatalogueSharingGuid = new("34a98714-4782-494e-8316-f29f9b7ad4f2");
    private static readonly Guid AnoServerSharingGuid = new("64f706d9-3586-4ce2-b761-863c047e4ca6");

    /// <summary>
    /// The SharingUID in DatabaseEntityPointerExported.json
    /// </summary>
    private const string ExportedPointerSharingUid = "1a4530a9-d63c-4ccb-a7ac-27d6139015bd";

    private static string ReadFixture(string name) => File.ReadAllText(Path.Combine(
        TestContext.CurrentContext.TestDirectory, "Curation", "JsonSerializationTests", "NewtonsoftFixtures", name));

    [Test]
    public void ShareDefinitionFile_OfCatalogue_WrittenByNewtonsoft_IsRead()
    {
        var definitions = new ShareManager(RepositoryLocator).GetShareDefinitionList(ReadFixture("Catalogue.sd"));

        Assert.That(definitions, Has.Count.EqualTo(3));

        var catalogue = definitions[0];
        Assert.Multiple(() =>
        {
            Assert.That(catalogue.SharingGuid, Is.EqualTo(CatalogueSharingGuid));
            Assert.That(catalogue.Type, Is.EqualTo(typeof(Catalogue)));
            Assert.That(catalogue.RelationshipProperties, Is.Empty);
            Assert.That(catalogue.Properties, Has.Count.EqualTo(60));
            Assert.That(catalogue.Properties["Name"], Is.EqualTo("NewtonsoftEraCatalogue"));
            Assert.That(catalogue.Properties["Acronym"], Is.EqualTo("NEC"));
            Assert.That(catalogue.Properties["Folder"], Is.EqualTo("\\"));
            Assert.That(catalogue.Properties["Description"],
                Is.EqualTo("Line one\r\nLine \"two\" with a tab\t, a backslash \\ and non-ASCII: café – £"));
            Assert.That(catalogue.Properties["Detail_Page_URL"], Is.EqualTo("https://example.org/detail?a=1&b=2"));
            Assert.That(catalogue.Properties["Periodicity"], Is.EqualTo((long)Catalogue.CataloguePeriodicity.Monthly));
            Assert.That(catalogue.Properties["IsDeprecated"], Is.True);
            Assert.That(catalogue.Properties["IsInternalDataset"], Is.False);

            // Newtonsoft read this back as a DateTime.  Today it stays a string until the import converts it
            Assert.That(catalogue.Properties["DatasetStartDate"], Is.EqualTo("2001-02-03T04:05:06"));

            // properties that were null are still there
            Assert.That(catalogue.Properties.ContainsKey("Ticket"));
            Assert.That(catalogue.Properties["Ticket"], Is.Null);
        });

        var chi = definitions[1];
        var dob = definitions[2];
        Assert.Multiple(() =>
        {
            Assert.That(chi.Type, Is.EqualTo(typeof(CatalogueItem)));
            Assert.That(chi.SharingGuid, Is.EqualTo(new Guid("eb7d5ff4-424f-4a82-a445-3646b46c97d1")));
            Assert.That(chi.Properties["Name"], Is.EqualTo("chi"));
            Assert.That(chi.Properties["Description"], Is.EqualTo("Patient identifier"));
            Assert.That(chi.Properties["Limitations"], Is.EqualTo("<none> & 'quoted'"));

            Assert.That(dob.Type, Is.EqualTo(typeof(CatalogueItem)));
            Assert.That(dob.Properties["Name"], Is.EqualTo("dob"));
            Assert.That(dob.Properties["Periodicity"], Is.EqualTo((long)Catalogue.CataloguePeriodicity.Yearly));
        });

        foreach (var item in new[] { chi, dob })
        {
            Assert.That(item.RelationshipProperties, Has.Count.EqualTo(1));
            var relationship = item.RelationshipProperties.Single();

            Assert.Multiple(() =>
            {
                Assert.That(relationship.Key.PropertyName, Is.EqualTo(nameof(CatalogueItem.Catalogue_ID)));
                Assert.That(relationship.Key.Cref, Is.EqualTo(typeof(Catalogue)));
                Assert.That(relationship.Key.Type, Is.EqualTo(RelationshipType.SharedObject));
                Assert.That(relationship.Value, Is.EqualTo(CatalogueSharingGuid));
            });
        }
    }

    [Test]
    public void ShareDefinitionFile_OfCatalogue_WrittenByNewtonsoft_IsImported()
    {
        var imported = new ShareManager(RepositoryLocator).ImportSharedObject(ReadFixture("Catalogue.sd")).ToArray();

        Assert.That(imported, Has.Length.EqualTo(3));
        var catalogue = (Catalogue)imported[0];
        var chi = (CatalogueItem)imported[1];
        var dob = (CatalogueItem)imported[2];

        Assert.Multiple(() =>
        {
            Assert.That(catalogue.Name, Is.EqualTo("NewtonsoftEraCatalogue"));
            Assert.That(catalogue.Acronym, Is.EqualTo("NEC"));
            Assert.That(catalogue.Description,
                Is.EqualTo("Line one\r\nLine \"two\" with a tab\t, a backslash \\ and non-ASCII: caf\u00e9 \u2013 \u00a3"));
            Assert.That(catalogue.Detail_Page_URL, Is.EqualTo(new Uri("https://example.org/detail?a=1&b=2")));
            Assert.That(catalogue.Browse_URL, Is.Null);
            Assert.That(catalogue.Periodicity, Is.EqualTo(Catalogue.CataloguePeriodicity.Monthly));
            Assert.That(catalogue.DatasetStartDate, Is.EqualTo(new DateTime(2001, 2, 3, 4, 5, 6)));
            Assert.That(catalogue.IsDeprecated, Is.True);
            Assert.That(catalogue.IsInternalDataset, Is.False);

            Assert.That(catalogue.CatalogueItems, Is.EquivalentTo(new[] { chi, dob }));
            Assert.That(chi.Name, Is.EqualTo("chi"));
            Assert.That(chi.Description, Is.EqualTo("Patient identifier"));
            Assert.That(chi.Limitations, Is.EqualTo("<none> & 'quoted'"));
            Assert.That(chi.Catalogue_ID, Is.EqualTo(catalogue.ID));
            Assert.That(dob.Name, Is.EqualTo("dob"));
            Assert.That(dob.Periodicity, Is.EqualTo(Catalogue.CataloguePeriodicity.Yearly));
            Assert.That(dob.Catalogue_ID, Is.EqualTo(catalogue.ID));
        });
    }

    [Test]
    public void ShareDefinitionFile_OfANOTable_WrittenByNewtonsoft_IsReadAndImported()
    {
        var shareManager = new ShareManager(RepositoryLocator);

        var definitions = shareManager.GetShareDefinitionList(ReadFixture("ANOTable.sd"));

        Assert.That(definitions, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(definitions[0].Type, Is.EqualTo(typeof(ExternalDatabaseServer)));
            Assert.That(definitions[0].SharingGuid, Is.EqualTo(AnoServerSharingGuid));
            Assert.That(definitions[1].Type, Is.EqualTo(typeof(ANOTable)));
            Assert.That(definitions[1].Properties["NumberOfIntegersToUseInAnonymousRepresentation"], Is.EqualTo(3L));

            var relationship = definitions[1].RelationshipProperties.Single();
            Assert.That(relationship.Key.PropertyName, Is.EqualTo(nameof(ANOTable.Server_ID)));
            Assert.That(relationship.Key.Cref, Is.EqualTo(typeof(ExternalDatabaseServer)));
            Assert.That(relationship.Value, Is.EqualTo(AnoServerSharingGuid));
        });

        // and the whole file imports, which is what a user does with it
        var imported = shareManager.ImportSharedObject(ReadFixture("ANOTable.sd")).ToArray();

        Assert.That(imported, Has.Length.EqualTo(2));
        var server = (ExternalDatabaseServer)imported[0];
        var anoTable = (ANOTable)imported[1];

        Assert.Multiple(() =>
        {
            Assert.That(server.Name, Is.EqualTo("NewtonsoftEraANOServer"));
            Assert.That(server.CreatedByAssembly, Is.EqualTo("Rdmp.Core/Databases.ANOStoreDatabase"));
            Assert.That(anoTable.TableName, Is.EqualTo("ANOChi"));
            Assert.That(anoTable.Suffix, Is.EqualTo("C"));
            Assert.That(anoTable.NumberOfIntegersToUseInAnonymousRepresentation, Is.EqualTo(3));
            Assert.That(anoTable.NumberOfCharactersToUseInAnonymousRepresentation, Is.EqualTo(2));
            Assert.That(anoTable.Server_ID, Is.EqualTo(server.ID));
            Assert.That(shareManager.GetExistingImportObject(AnoServerSharingGuid), Is.EqualTo(server));
        });
    }

    [Test]
    public void DictionaryWithObjectKeys_WrittenByNewtonsoft_IsRead()
    {
        var dictionary = (Dictionary<RelationshipAttribute, Guid>)JsonConvertExtensions.DeserializeObject(
            ReadFixture("RelationshipDictionary.json"), typeof(Dictionary<RelationshipAttribute, Guid>), RepositoryLocator);

        Assert.That(dictionary, Has.Count.EqualTo(2));

        var shared = dictionary.Single(kvp => kvp.Key.PropertyName == "Catalogue_ID");
        var local = dictionary.Single(kvp => kvp.Key.PropertyName == "Server_ID");

        Assert.Multiple(() =>
        {
            Assert.That(shared.Key.Cref, Is.EqualTo(typeof(Catalogue)));
            Assert.That(shared.Key.Type, Is.EqualTo(RelationshipType.SharedObject));
            Assert.That(shared.Key.ValueGetter, Is.Null);
            Assert.That(shared.Value, Is.EqualTo(new Guid("11111111-2222-3333-4444-555555555555")));

            Assert.That(local.Key.Cref, Is.EqualTo(typeof(ExternalDatabaseServer)));
            Assert.That(local.Key.Type, Is.EqualTo(RelationshipType.LocalReference));
            Assert.That(local.Key.ValueGetter, Is.EqualTo("GetServer"));
            Assert.That(local.Value, Is.EqualTo(Guid.Empty));
        });
    }

    [Test]
    public void EmptyDictionary_WrittenByNewtonsoft_IsRead()
    {
        var dictionary = (Dictionary<RelationshipAttribute, Guid>)JsonConvertExtensions.DeserializeObject(
            ReadFixture("EmptyRelationshipDictionary.json"), typeof(Dictionary<RelationshipAttribute, Guid>),
            RepositoryLocator);

        Assert.That(dictionary, Is.Empty);
    }

    [Test]
    public void DictionaryWithObjectKeys_IsWrittenAsNewtonsoftWroteIt()
    {
        // the dictionary that RelationshipDictionary.json was written from
        var dictionary = new Dictionary<RelationshipAttribute, Guid>
        {
            {
                new RelationshipAttribute(typeof(Catalogue), RelationshipType.SharedObject, "Catalogue_ID"),
                new Guid("11111111-2222-3333-4444-555555555555")
            },
            {
                new RelationshipAttribute(typeof(ExternalDatabaseServer), RelationshipType.LocalReference, "Server_ID")
                    { ValueGetter = "GetServer" },
                Guid.Empty
            }
        };

        AssertIsTheSameJsonDocument(JsonConvertExtensions.SerializeObject(dictionary, RepositoryLocator),
            ReadFixture("RelationshipDictionary.json"));
    }

    [TestCase("Catalogue.sd")]
    [TestCase("ANOTable.sd")]
    public void ShareDefinitionFile_ReadAndWrittenAgain_IsWrittenAsNewtonsoftWroteIt(string fixture)
    {
        var definitions = new ShareManager(RepositoryLocator).GetShareDefinitionList(ReadFixture(fixture));

        // as ExecuteCommandExportObjectsToFile writes a .sd file
        AssertIsTheSameJsonDocument(JsonConvertExtensions.SerializeObject(definitions, RepositoryLocator),
            ReadFixture(fixture));
    }

    /// <summary>
    /// Asserts that <paramref name="written"/> is the JSON document that Newtonsoft wrote: the same objects, arrays (in the
    /// same order) and values.  Three things are allowed to differ, none of which a reader of the file can see:
    /// <list type="bullet">
    /// <item>the order of the properties of an object, and how characters in strings are escaped</item>
    /// <item>the version in an assembly qualified type name, which is the version of the Rdmp.Core that wrote the file</item>
    /// <item>the TypeId that Newtonsoft wrote for a <see cref="RelationshipAttribute"/>: it is a property of every
    /// Attribute, cannot be set and is no longer written</item>
    /// </list>
    /// </summary>
    private static void AssertIsTheSameJsonDocument(string written, string writtenByNewtonsoft)
    {
        var actual = JsonNode.Parse(WithoutAssemblyVersions(written));
        var expected = JsonNode.Parse(WithoutAssemblyVersions(writtenByNewtonsoft));

        Assert.That(RemoveTypeId(actual), Is.EqualTo(0), "TypeId is not expected in what is written today");
        RemoveTypeId(expected);

        Assert.That(JsonNode.DeepEquals(actual, expected), Is.True,
            () => $"Expected:{Environment.NewLine}{expected.ToJsonString()}{Environment.NewLine}But was:{Environment.NewLine}{actual.ToJsonString()}");
    }

    private static string WithoutAssemblyVersions(string json) =>
        Regex.Replace(json, @"Version=\d+(\.\d+)*", "Version=x");

    /// <summary>
    /// Removes every property called TypeId under <paramref name="node"/> and returns how many there were
    /// </summary>
    private static int RemoveTypeId(JsonNode node)
    {
        switch (node)
        {
            case JsonObject o:
                return (o.Remove("TypeId") ? 1 : 0) + o.Select(p => p.Value).ToArray().Sum(RemoveTypeId);
            case JsonArray a:
                return a.Sum(RemoveTypeId);
            default:
                return 0;
        }
    }

    [Test]
    public void ANOPlan_WrittenByNewtonsoft_IsRead()
    {
        // the objects that the plan in the file points to, made in the order that gives them the IDs the file was written with
        var extractionInformation = WhenIHaveA<ExtractionInformation>();
        var catalogue = extractionInformation.CatalogueItem.Catalogue;
        var chi = extractionInformation.ColumnInfo;
        var tableInfo = chi.TableInfo;
        var dob = new ColumnInfo(Repository, "[db]..[tbl].[dob]", "datetime", tableInfo);
        var dobItem = new CatalogueItem(Repository, catalogue, "dob");
        dobItem.SetColumnInfo(dob);
        _ = new ExtractionInformation(Repository, dobItem, dob, dob.Name);

        Assert.Multiple(() =>
        {
            Assert.That(catalogue.ID, Is.EqualTo(3), "ANOPlan.json points to Catalogue 3");
            Assert.That(tableInfo.ID, Is.EqualTo(1), "ANOPlan.json points to TableInfo 1");
            Assert.That(chi.ID, Is.EqualTo(2), "ANOPlan.json points to ColumnInfo 2");
            Assert.That(dob.ID, Is.EqualTo(6), "ANOPlan.json points to ColumnInfo 6");
        });

        // as ForwardEngineerANOCatalogueUI loads a plan that the user saved
        var plan = (ForwardEngineerANOCataloguePlanManager)JsonConvertExtensions.DeserializeObject(
            ReadFixture("ANOPlan.json"), typeof(ForwardEngineerANOCataloguePlanManager), RepositoryLocator);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Catalogue, Is.EqualTo(catalogue));
            Assert.That(plan.TableInfos, Is.EqualTo(new[] { tableInfo }));
            Assert.That(plan.DateColumn, Is.EqualTo(dob));
            Assert.That(plan.StartDate, Is.EqualTo(new DateTime(2015, 6, 7)));
            Assert.That(plan.Plans, Has.Count.EqualTo(2));
        });

        Assert.Multiple(() =>
        {
            Assert.That(plan.GetPlanForColumnInfo(chi).Plan, Is.EqualTo(Plan.Drop));
            Assert.That(plan.GetPlanForColumnInfo(chi).ExtractionCategoryIfAny, Is.Null);
            Assert.That(plan.GetPlanForColumnInfo(chi).ColumnInfo, Is.EqualTo(chi));

            Assert.That(plan.GetPlanForColumnInfo(dob).Plan, Is.EqualTo(Plan.PassThroughUnchanged));
            Assert.That(plan.GetPlanForColumnInfo(dob).ExtractionCategoryIfAny,
                Is.EqualTo(ExtractionCategory.SpecialApprovalRequired));
            Assert.That(plan.GetPlanForColumnInfo(dob).ANOTable, Is.Null);
            Assert.That(plan.GetPlanForColumnInfo(dob).Dilution, Is.Null);
        });
    }

    [Test]
    public void ANOPlan_ReadAndWrittenAgain_IsWrittenAsNewtonsoftWroteIt()
    {
        // the objects that the plan in the file points to: see ANOPlan_WrittenByNewtonsoft_IsRead
        var extractionInformation = WhenIHaveA<ExtractionInformation>();
        var catalogue = extractionInformation.CatalogueItem.Catalogue;
        var dob = new ColumnInfo(Repository, "[db]..[tbl].[dob]", "datetime", extractionInformation.ColumnInfo.TableInfo);
        var dobItem = new CatalogueItem(Repository, catalogue, "dob");
        dobItem.SetColumnInfo(dob);
        _ = new ExtractionInformation(Repository, dobItem, dob, dob.Name);

        var plan = JsonConvertExtensions.DeserializeObject(ReadFixture("ANOPlan.json"),
            typeof(ForwardEngineerANOCataloguePlanManager), RepositoryLocator);

        // as ForwardEngineerANOCatalogueUI saves a plan
        var written = JsonConvertExtensions.SerializeObject(plan, RepositoryLocator);

        AssertIsTheSameJsonDocument(written, ReadFixture("ANOPlan.json"));

        // here the order of the properties does matter: RDMP 9.0.1 and earlier cannot read a plan in which Catalogue comes
        // before Plans ("An item with the same key has already been added")
        Assert.That(JsonNode.Parse(written)!.AsObject().Select(p => p.Key),
            Is.EqualTo(JsonNode.Parse(ReadFixture("ANOPlan.json"))!.AsObject().Select(p => p.Key)));
    }

    [TestCase("DatabaseEntityPointer.json", false)]
    [TestCase("DatabaseEntityPointerExported.json", true)]
    public void DatabaseEntityPointer_IsWrittenAsNewtonsoftWroteIt(string fixture, bool exported)
    {
        var catalogue = new Catalogue(Repository, "Fish");
        Assert.That(catalogue.ID, Is.EqualTo(1));

        if (exported)
        {
            // give the Catalogue the SharingUID that it had when the file was written
            var export = new ShareManager(RepositoryLocator).GetNewOrExistingExportFor(catalogue);
            export.SharingUID = ExportedPointerSharingUid;
            export.SaveToDatabase();
        }

        var toWrite = new ClassWithPointerAndNoDefaultConstructor(RepositoryLocator)
        {
            Title = "War and Pieces",
            SelectedCatalogue = catalogue
        };

        // the pointer is an object with the one property PersistenceString, which is all that RDMP 9.0.1 accepts
        Assert.That(JsonConvertExtensions.SerializeObject(toWrite, RepositoryLocator), Is.EqualTo(ReadFixture(fixture)));
    }

    [Test]
    public void DatabaseEntityPointer_WithTypeProperty_IsStillRead()
    {
        // development builds wrote the name of the class into the pointer between December 2025 and the 9.0.2 release
        var catalogue = new Catalogue(Repository, "Fish");

        var read = (ClassWithPointerAndNoDefaultConstructor)JsonConvertExtensions.DeserializeObject(
            $"{{\"Title\":\"t\",\"SelectedCatalogue\":{{\"$type\":\"Catalogue\",\"PersistenceString\":\"Catalogue|{catalogue.ID}|MemoryDataExportRepository|\"}}}}",
            typeof(ClassWithPointerAndNoDefaultConstructor), RepositoryLocator);

        Assert.That(read.SelectedCatalogue, Is.EqualTo(catalogue));
    }

    [Test]
    public void DatabaseEntityPointer_WrittenByNewtonsoft_IsRead()
    {
        var catalogue = new Catalogue(Repository, "Fish");
        Assert.That(catalogue.ID, Is.EqualTo(1), "DatabaseEntityPointer.json points to Catalogue 1");

        var read = (ClassWithPointerAndNoDefaultConstructor)JsonConvertExtensions.DeserializeObject(
            ReadFixture("DatabaseEntityPointer.json"), typeof(ClassWithPointerAndNoDefaultConstructor), RepositoryLocator);

        Assert.Multiple(() =>
        {
            Assert.That(read.Title, Is.EqualTo("War and Pieces"));
            Assert.That(read.SelectedCatalogue, Is.EqualTo(catalogue));
            Assert.That(read.SelectedCatalogue.Name, Is.EqualTo("Fish"));

            // there is no default constructor: the one that takes the repository locator was picked
            Assert.That(read.ConstructedWith, Is.SameAs(RepositoryLocator));
        });
    }

    [Test]
    public void DatabaseEntityPointer_ToNothing_WrittenByNewtonsoft_IsRead()
    {
        var read = (ClassWithPointerAndNoDefaultConstructor)JsonConvertExtensions.DeserializeObject(
            ReadFixture("DatabaseEntityNullPointer.json"), typeof(ClassWithPointerAndNoDefaultConstructor),
            RepositoryLocator);

        Assert.Multiple(() =>
        {
            Assert.That(read.Title, Is.Null);
            Assert.That(read.SelectedCatalogue, Is.Null);
        });
    }

    [Test]
    public void DatabaseEntityPointer_ToExportedObject_WrittenByNewtonsoft_IsReadByID()
    {
        var catalogue = new Catalogue(Repository, "Fish");
        Assert.That(catalogue.ID, Is.EqualTo(1), "DatabaseEntityPointerExported.json points to Catalogue 1");

        var read = (ClassWithPointerAndNoDefaultConstructor)JsonConvertExtensions.DeserializeObject(
            ReadFixture("DatabaseEntityPointerExported.json"), typeof(ClassWithPointerAndNoDefaultConstructor),
            RepositoryLocator);

        Assert.That(read.SelectedCatalogue, Is.EqualTo(catalogue));
    }

    [Test]
    public void DatabaseEntityPointer_ToExportedObject_WrittenByNewtonsoft_IsReadAsTheLocalImport()
    {
        // Catalogue 1, which the pointer names by ID, and the object that the share was imported as here
        var sameIdAsInTheFile = new Catalogue(Repository, "Fish");
        var importedAs = new Catalogue(Repository, "Imported fish");
        Assert.That(sameIdAsInTheFile.ID, Is.EqualTo(1));

        new ShareManager(RepositoryLocator).GetImportAs(ExportedPointerSharingUid, importedAs);

        var read = (ClassWithPointerAndNoDefaultConstructor)JsonConvertExtensions.DeserializeObject(
            ReadFixture("DatabaseEntityPointerExported.json"), typeof(ClassWithPointerAndNoDefaultConstructor),
            RepositoryLocator);

        Assert.That(read.SelectedCatalogue, Is.EqualTo(importedAs));
    }

    /// <summary>
    /// The shape of the class that DatabaseEntityPointer.json was written from: a pointer to a database object, an ordinary
    /// property and no default constructor
    /// </summary>
    public class ClassWithPointerAndNoDefaultConstructor
    {
        public string Title { get; set; }

        public Catalogue SelectedCatalogue { get; set; }

        internal readonly IRDMPPlatformRepositoryServiceLocator ConstructedWith;

        public ClassWithPointerAndNoDefaultConstructor(IRDMPPlatformRepositoryServiceLocator locator)
        {
            ConstructedWith = locator;
        }
    }
}
