//
// Copyright (c) .NET Foundation and Contributors
// Portions Copyright (c) Microsoft Corporation.  All rights reserved.
// See LICENSE file in the project root for full license information.
//
// Resource generation for SDK projects is owned by this implementation.
// The VS extension retains a legacy processor for non-SDK projects and its
// custom tool; image backend changes here must not be copied there automatically.

using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections;
using System.Diagnostics;
#if NETFRAMEWORK
using System.Drawing;
using System.Drawing.Imaging;
#endif
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Resources;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;

namespace nanoFramework.Tools
{

    /// <summary>
    /// This class handles the processing of source resource files into compiled resource files.
    /// Its designed to be called from a separate AppDomain so that any files locked by ResXResourceReader
    /// can be released.
    /// </summary>
    internal sealed class ProcessResourceFiles : MarshalByRefObject
    {

        #region fields
        /// <summary>
        /// Resource list (used to preserve resource ordering, primarily for easier testing)
        /// </summary>
        private ArrayList resources = new ArrayList();

        /// <summary>
        /// Mirror resource list, used to check for duplicates
        /// </summary>
        private Hashtable resourcesHashTable = new Hashtable(StringComparer.InvariantCultureIgnoreCase);

        /// <summary>
        /// Logger for any messages or errors
        /// </summary>
        private TaskLoggingHelper logger = null;

        public string StronglyTypedNamespace { get; set; }

        /// <summary>
        /// Class name for the strongly typed resources.
        /// Getter provided since the processor may choose a default.
        /// </summary>
        public string StronglyTypedClassName { get; set; }

        /// <summary>
        /// List of assemblies to use for type resolution within resx files
        /// </summary>
        private AssemblyName[] assemblyList;

        /// <summary>
        /// List of input files to process.
        /// </summary>
        private ITaskItem[] inFiles;

        /// <summary>
        /// List of output files to process.
        /// </summary>
        private ITaskItem[] outFiles;

        public bool GenerateNestedEnums { get; set; } = true;

        public bool GenerateInternalClass { get; set; } = true;

        public bool IsMscorlib { get; set; } = false;


        /// <summary>
        /// List of output files that we failed to create due to an error.
        /// See note in RemoveUnsuccessfullyCreatedResourcesFromOutputResources()
        /// </summary>
        internal ArrayList UnsuccessfullyCreatedOutFiles
        {
            get
            {
                if (null == unsuccessfullyCreatedOutFiles)
                {
                    unsuccessfullyCreatedOutFiles = new ArrayList();
                }
                return unsuccessfullyCreatedOutFiles;
            }
        }
        private ArrayList unsuccessfullyCreatedOutFiles;

        /// <summary>
        /// Whether we successfully created the STR class
        /// </summary>
        internal bool StronglyTypedResourceSuccessfullyCreated { get; private set; } = false;

        /// <summary>
        /// Indicates whether the resource reader should use the source file's
        /// directory to resolve relative file paths.
        /// </summary>
        private bool useSourcePath = false;

        private ITaskItem _inTaskItem;
        private ITaskItem _outTaskItem;

        #endregion

        /// <summary>
        /// Process all files.
        /// </summary>
        internal void Run(TaskLoggingHelper log, AssemblyName[] assemblies, ITaskItem[] inputs, ITaskItem[] outputs, bool sourcePath)
        {
            logger = log;
            assemblyList = assemblies;
            inFiles = inputs;
            outFiles = outputs;
            useSourcePath = sourcePath;

            for (int i = 0; i < inFiles.Length; ++i)
            {
                if (!ProcessFile(inFiles[i], outFiles[i]))
                {
                    UnsuccessfullyCreatedOutFiles.Add(outFiles[i].ItemSpec);
                }
            }
        }

        private void Init()
        {
            resources.Clear();
            resourcesHashTable.Clear();
        }

        private void InitFileProcessing(ITaskItem inTaskItem, ITaskItem outTaskItem)
        {
            Init();

            _inTaskItem = inTaskItem;
            _outTaskItem = outTaskItem;
        }

        #region Code from ResGen.EXE
        /// <summary>
        /// Read all resources from a file and write to a new file in the chosen format
        /// </summary>
        /// <remarks>Uses the input and output file extensions to determine their format</remarks>
        /// <param name="inFile">Input resources file</param>
        /// <param name="outFile">Output resources file</param>
        /// <returns>True if conversion was successful, otherwise false</returns>
        private bool ProcessFile(ITaskItem inTaskItem, ITaskItem outTaskItem)
        {
            InitFileProcessing(inTaskItem, outTaskItem);

            string inFile = inTaskItem.ItemSpec;
            string outFile = outTaskItem.ItemSpec;

            if (GetFormat(inFile) == Format.Error)
            {
                logger.LogError("GenerateResource.UnknownFileExtension", Path.GetExtension(inFile), inFile);
                return false;
            }
            if (GetFormat(outFile) == Format.Error)
            {
                logger.LogError("GenerateResource.UnknownFileExtension", Path.GetExtension(outFile), outFile);
                return false;
            }

            //            logger.LogMessage("GenerateResource.ProcessingFile", inFile, outFile);

            try
            {
                ReadResources(inFile, useSourcePath);
            }
            catch (ArgumentException ae)
            {
                if (ae.InnerException is XmlException)
                {
                    XmlException xe = (XmlException)ae.InnerException;
                    logger.LogError(null, inFile, xe.LineNumber, xe.LinePosition, 0, 0, "General.InvalidResxFile", xe.Message);
                }
                else
                {
                    logger.LogError(null, inFile, 0, 0, 0, 0, "General.InvalidResxFile", ae.Message);
                }
                return false;
            }
            catch (XmlException xe)
            {
                logger.LogError(null, inFile, xe.LineNumber, xe.LinePosition, 0, 0, "General.InvalidResxFile", xe.Message);
                return false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // failed to read a file linked in the resx
                logger.LogError(null, null, null, inFile, 0, 0, 0, 0, "Cannot read linked resource file: {0}", e.Message);
                return false;
            }
#if MSBUILD_SOURCES
            catch (Exception e)
            {
                ExceptionHandling.RethrowUnlessFileIO(e);
                logger.LogError(null, inFile, 0, 0, 0, 0, "General.InvalidResxFile", e.Message);

                // We need to give meaningful error messages to the user.
                // Note that ResXResourceReader wraps any exception it gets
                // in an ArgumentException with the message "Invalid ResX input."
                // If you don't look at the InnerException, you have to attach
                // a debugger to find the problem.
                if (e.InnerException != null)
                {
                    Exception inner = e.InnerException;
                    StringBuilder sb = new StringBuilder(200);
                    sb.Append(e.Message);
                    while (inner != null)
                    {
                        sb.Append(" ---> ");
                        sb.Append(inner.GetType().Name);
                        sb.Append(": ");
                        sb.Append(inner.Message);
                        inner = inner.InnerException;
                    }
                    logger.LogError(null, inFile, 0, 0, 0, 0, "General.InvalidResxFile", sb.ToString());
                }
                return false;
            }
#endif
            catch
            {
                throw;
            }

            try
            {
                WriteResources(outFile);
            }
            catch (IOException io)
            {
                logger.LogError("GenerateResource.CannotWriteOutput", outFile, io.Message);

                if (File.Exists(outFile))
                {
                    logger.LogError("GenerateResource.CorruptOutput", outFile);
                    try
                    {
                        File.Delete(outFile);
                    }
                    catch (Exception e)
                    {
                        logger.LogWarning("GenerateResource.DeleteCorruptOutputFailed", outFile, e.Message);
                    }
                }
                return false;
            }
#if MSBUILD_SOURCES
            catch (Exception e)
            {
                ExceptionHandling.RethrowUnlessFileIO(e);
                logger.LogError("GenerateResource.CannotWriteOutput", outFile, e.Message);
                return false;
            }
#endif
            catch
            {
                throw;
            }

            return true;
        }

        /// <summary>
        /// Figure out the format of an input resources file from the extension
        /// </summary>
        /// <param name="filename">Input resources file</param>
        /// <returns>Resources format</returns>
        private Format GetFormat(string filename)
        {
            string extension = Path.GetExtension(filename);
            if (String.Compare(extension, ".txt", true, CultureInfo.InvariantCulture) == 0 ||
                String.Compare(extension, ".restext", true, CultureInfo.InvariantCulture) == 0)
            {
                return Format.Text;
            }
            else if (String.Compare(extension, ".resx", true, CultureInfo.InvariantCulture) == 0)
            {
                return Format.XML;
            }
            else if (String.Compare(extension, ".resources", true, CultureInfo.InvariantCulture) == 0)
            {
                return Format.Binary;
            }
            else if (String.Compare(extension, ".nanoresources", true, CultureInfo.InvariantCulture) == 0)
            {
                return Format.NanoResources;
            }
            else
            {
                return Format.Error;
            }
        }

        /// <summary>
        /// Text files are just name/value pairs.  ResText is the same format
        /// with a unique extension to work around some ambiguities with MSBuild
        /// ResX is our existing XML format from V1.
        /// </summary>
        private enum Format
        {
            Text, // .txt or .restext
            XML, // .resx
            Binary, // .resources
            NanoResources, //.nanoresources
            Error, // anything else
        }

        /// <summary>
        /// Reads the resources out of the specified file and populates the
        /// resources hashtable.
        /// </summary>
        /// <param name="filename">Filename to load</param>
        /// <param name="shouldUseSourcePath">Whether to resolve paths in the
        /// resources file relative to the resources file location</param>
        public void ReadResources(String filename, bool shouldUseSourcePath)
        {
            // Reset state
            //            resources.Clear();
            //            resourcesHashTable.Clear();

            Format format = GetFormat(filename);
            switch (format)
            {
                case Format.Text:
                    ReadTextResources(filename);
                    break;

                case Format.XML:
#if NETFRAMEWORK
                    ResXResourceReader resXReader = null;
                    if (assemblyList != null)
                    {
                        resXReader = new ResXResourceReader(filename, assemblyList);
                    }
                    else
                    {
                        resXReader = new ResXResourceReader(filename);
                    }
                    if (shouldUseSourcePath)
                    {
                        String fullPath = Path.GetFullPath(filename);
                        resXReader.BasePath = Path.GetDirectoryName(fullPath);
                    }
                    // ReadResources closes the reader for us
                    ReadResources(resXReader, filename);
#else
                    {
                        string basePath = shouldUseSourcePath
                            ? Path.GetDirectoryName(Path.GetFullPath(filename))
                            : null;
                        using (StreamReader sr = new StreamReader(filename))
                        {
                            ReadResources(new NanoResxResourceReader(sr, basePath), filename);
                        }
                    }
#endif
                    break;

                case Format.Binary:
                    ReadResources(new ResourceReader(filename), filename); // closes reader for us
                    break;
                case Format.NanoResources:
                    Debug.Fail("Unknown format " + format.ToString());
                    break;

                default:
                    // We should never get here, we've already checked the format
                    Debug.Fail("Unknown format " + format.ToString());
                    return;
            }
            //logger.LogMessage(BuildEventImportance.Low/*MessageImportance.Low*/, "GenerateResource.ReadResourceMessage", resources.Count, filename);
        }

        /// <summary>
        /// Write resources from the resources ArrayList to the specified output file
        /// </summary>
        /// <param name="filename">Output resources file</param>
        public void WriteResources(String filename)
        {
            Format format = GetFormat(filename);
            switch (format)
            {
                case Format.Text:
                    WriteTextResources(filename);
                    break;

                case Format.XML:
#if NETFRAMEWORK
                    WriteResources(new ResXResourceWriter(filename)); // closes writer for us
                    break;
#else
                    throw new NotSupportedException("Writing .resx output is not supported on this build host.");
#endif

                case Format.Binary:
                    WriteResources(new ResourceWriter(filename)); // closes writer for us
                    break;

                case Format.NanoResources:
                    WriteResources(new NanoResourceWriter(filename)); // closes writer for us
                    break;
                default:
                    // We should never get here, we've already checked the format
                    Debug.Fail("Unknown format " + format.ToString());
                    break;
            }
        }

        private void CreateStronglyTypedResources(CodeDomProvider provider, TextWriter writer, string resourceName, out string[] errors)
        {
            CodeCompileUnit ccu = CreateStronglyTypedResourceFile(resourceName, resources,
                StronglyTypedClassName, StronglyTypedNamespace, provider, out errors);
            CodeGeneratorOptions codeGenOptions = new CodeGeneratorOptions();
            codeGenOptions.BlankLinesBetweenMembers = false;
            codeGenOptions.BracingStyle = "C";

            provider.GenerateCodeFromCompileUnit(ccu, writer, codeGenOptions);
            writer.Flush();
        }

        public void CreateStronglyTypedResources(string inputFileName, CodeDomProvider provider, TextWriter writer, string resourceName)
        {
            Init();

            ReadResources(inputFileName, true);

            string[] errors = null;

            CreateStronglyTypedResources(provider, writer, resourceName, out errors);

            if (errors != null && errors.Length > 0)
            {
                throw new ApplicationException(errors[0]);
            }

            StronglyTypedResourceSuccessfullyCreated = true;
        }

        /// <summary>
        /// Generates the C# strongly typed resource class for a .resx file and returns it as a string.
        /// Used by the build task, which runs this in a separate AppDomain (on .NET Framework), where a CodeDomProvider
        /// and TextWriter can't be passed across the boundary.
        /// </summary>
        public string CreateStronglyTypedResourcesCode(string inputFileName, string className, string classNamespace)
        {
            StronglyTypedClassName = className;
            StronglyTypedNamespace = classNamespace;

            string resourceName = string.IsNullOrEmpty(classNamespace) ? className : $"{classNamespace}.{className}";

            // CodeDom localizes the auto-generated header to the UI culture, keep it stable regardless of the machine language
            CultureInfo uiCulture = System.Threading.Thread.CurrentThread.CurrentUICulture;
            System.Threading.Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;

            try
            {
                using (CodeDomProvider provider = new Microsoft.CSharp.CSharpCodeProvider())
                using (StringWriter writer = new StringWriter(CultureInfo.InvariantCulture))
                {
                    CreateStronglyTypedResources(inputFileName, provider, writer, resourceName);

                    return writer.ToString();
                }
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentUICulture = uiCulture;
            }
        }

        /// <summary>
        /// Generates a strongly typed resource class from in-memory .resx content.
        /// Used by the VS custom tool so that unsaved designer edits are reflected
        /// immediately without waiting for the file to be written to disk.
        /// </summary>
        public void CreateStronglyTypedResources(string inputFileName, string inputFileContent, CodeDomProvider provider, TextWriter writer, string resourceName)
        {
            Init();

            ReadResources(inputFileName, inputFileContent, true);

            string[] errors = null;

            CreateStronglyTypedResources(provider, writer, resourceName, out errors);

            if (errors != null && errors.Length > 0)
            {
                throw new ApplicationException(errors[0]);
            }

            StronglyTypedResourceSuccessfullyCreated = true;
        }

        /// <summary>
        /// Reads resources from in-memory .resx content. For ResXFileRef entries the
        /// linked files are still resolved from disk using the directory of
        /// <paramref name="filename"/> as the base path.
        /// </summary>
        public void ReadResources(String filename, string fileContent, bool shouldUseSourcePath)
        {
            Format format = GetFormat(filename);
            if (format == Format.XML)
            {
                string basePath = shouldUseSourcePath
                    ? Path.GetDirectoryName(Path.GetFullPath(filename))
                    : null;
#if NETFRAMEWORK
                ResXResourceReader resXReader = assemblyList != null
                    ? new ResXResourceReader(new StringReader(fileContent), assemblyList)
                    : new ResXResourceReader(new StringReader(fileContent));
                if (basePath != null)
                {
                    resXReader.BasePath = basePath;
                }
                ReadResources(resXReader, filename);
#else
                using (StringReader sr = new StringReader(fileContent))
                {
                    ReadResources(new NanoResxResourceReader(sr, basePath), filename);
                }
#endif
            }
            else
            {
                ReadResources(filename, shouldUseSourcePath);
            }
        }

        private CodeNamespace CreateNamespace(CodeCompileUnit ccu, string ns, Hashtable tableNamespaces)
        {
            CodeNamespace codeNamespace = (CodeNamespace)tableNamespaces[ns];

            if (codeNamespace == null)
            {
                codeNamespace = new CodeNamespace(ns);
                ccu.Namespaces.Add(codeNamespace);
                tableNamespaces[ns] = codeNamespace;
            }

            return codeNamespace;
        }

        private CodeTypeDeclaration CreateTypeDeclaration(CodeNamespace codeNamespace, string type, Hashtable tableTypes)
        {
            CodeTypeDeclaration codeTypeDeclaration = (CodeTypeDeclaration)tableTypes[type];

            if (codeTypeDeclaration == null)
            {
                int iPlus = type.LastIndexOf('+');

                if (iPlus < 0)
                {
                    codeTypeDeclaration = new CodeTypeDeclaration(type);
                    codeTypeDeclaration.IsPartial = true;

                    codeNamespace.Types.Add(codeTypeDeclaration);
                }
                else
                {
                    string typeBase = type.Substring(0, iPlus);
                    string typeNested = type.Substring(iPlus + 1);

                    CodeTypeDeclaration codeTypeDeclarationBase = CreateTypeDeclaration(codeNamespace, typeBase, tableTypes);
                    codeTypeDeclaration = new CodeTypeDeclaration(typeNested);

                    codeTypeDeclarationBase.Members.Add(codeTypeDeclaration);
                }

                MakeInternalIfNecessary(codeTypeDeclaration);
                tableTypes[type] = codeTypeDeclaration;
            }

            return codeTypeDeclaration;
        }

        private void CreateHelperMethod(CodeTypeDeclaration codeTypeDeclaration, Entry.ResourceTypeDescription typeDesciption, string parameterType)
        {

            /*
                    public static <typeDescription.runtimeType> <typeDescription.helperName> (<parameterType> id)
                    {
                        return (<typeDescription.runtimeType>)<getObjectClass>.GetObject( <codeTypeDeclaration>.ResourceManager, id );
                    }

             for example

                    public static Font GetFont( FontTag id )
                    {
                        return (Font)Microsoft.SPOT.ResourcesUtility.GetObject( MyResources.ResourceManager, FontTag id );
                    }

            */

            CodeMemberMethod method = new CodeMemberMethod();
            CodeParameterDeclarationExpression parameterIdDeclaration = new CodeParameterDeclarationExpression(parameterType, "id");
            CodeVariableReferenceExpression parameterIdReference = new CodeVariableReferenceExpression(parameterIdDeclaration.Name);
            codeTypeDeclaration.Members.Add(method);

            method.Name = typeDesciption.helperName;
            method.Parameters.Add(parameterIdDeclaration);
            method.ReturnType = new CodeTypeReference(typeDesciption.runtimeType);

            method.Attributes = MemberAttributes.Public | MemberAttributes.Static;
            MakeInternalIfNecessary(method);

            string getObjectClass = IsMscorlib ? "System.Resources.ResourceManager" : "nanoFramework.Runtime.Native.ResourceUtility";

            CodeVariableReferenceExpression expresionId = new CodeVariableReferenceExpression("id");
            CodeTypeReferenceExpression spotResourcesReference = new CodeTypeReferenceExpression(getObjectClass);
            CodePropertyReferenceExpression resourceManagerReference = new CodePropertyReferenceExpression(null, "ResourceManager");
            CodeExpression expressionGetObject = new CodeMethodInvokeExpression(spotResourcesReference, "GetObject", resourceManagerReference, expresionId);
            CodeExpression expressionValue = new CodeCastExpression(typeDesciption.runtimeType, expressionGetObject);
            CodeMethodReturnStatement statementReturn = new CodeMethodReturnStatement(expressionValue);
            method.Statements.Add(statementReturn);
        }

        private void MakeInternalIfNecessary(CodeTypeDeclaration codeTypeDeclaration)
        {
            if (GenerateInternalClass)
            {
                codeTypeDeclaration.TypeAttributes &= ~TypeAttributes.VisibilityMask;
                codeTypeDeclaration.TypeAttributes |= TypeAttributes.NestedAssembly;
            }
        }

        private void MakeInternalIfNecessary(CodeTypeMember codeTypeMember)
        {
            if (GenerateInternalClass)
            {
                codeTypeMember.Attributes &= ~MemberAttributes.AccessMask;
                codeTypeMember.Attributes |= MemberAttributes.Assembly;
            }
        }


        private CodeCompileUnit CreateStronglyTypedResourceFile(string resourceName, ArrayList resources, string className, string ns, CodeDomProvider provider, out string[] errors)
        {
            //create list of classes needed to be emitted.
            CodeCompileUnit ccu = new CodeCompileUnit();

            Hashtable tableNamespaces = new Hashtable();
            Hashtable tableTypes = new Hashtable();
            Hashtable tableHelperFunctionsNeeded = new Hashtable();
            ArrayList[] resourceTypesUsed = new ArrayList[NanoResourceFile.ResourceHeader.RESOURCE_Max + 1];

            CodeNamespace codeNamespace;
            CodeTypeDeclaration codeTypeDeclaration;

            //break down resources by enum
            for (int iEntry = 0; iEntry < resources.Count; iEntry++)
            {
                Entry entry = (Entry)resources[iEntry];

                if (resourceTypesUsed[entry.ResourceType] == null)
                {
                    resourceTypesUsed[entry.ResourceType] = new ArrayList();
                }

                if (!resourceTypesUsed[entry.ResourceType].Contains(entry.ClassName))
                {
                    resourceTypesUsed[entry.ResourceType].Add(entry.ClassName);
                }

                codeNamespace = CreateNamespace(ccu, entry.Namespace, tableNamespaces);
                codeTypeDeclaration = CreateTypeDeclaration(codeNamespace, entry.ClassName, tableTypes);

                if (!codeTypeDeclaration.IsEnum)
                {
                    //only initialize once
                    codeTypeDeclaration.IsEnum = true;
                    codeTypeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.SerializableAttribute"));
                    codeTypeDeclaration.BaseTypes.Add(new CodeTypeReference(typeof(short)));
                }

                CodeMemberField codeMemberField = new CodeMemberField(entry.ClassName, entry.Field);
                codeMemberField.Attributes = MemberAttributes.Const | MemberAttributes.Static;

                CodePrimitiveExpression codeExpression = new CodePrimitiveExpression(entry.Id);
                codeMemberField.InitExpression = codeExpression;
                //set constant value??!!
                int iField = codeTypeDeclaration.Members.Add(codeMemberField);

            }

            //emit helper functions

            codeNamespace = CreateNamespace(ccu, ns, tableNamespaces);
            codeTypeDeclaration = CreateTypeDeclaration(codeNamespace, className, tableTypes);
            MakeInternalIfNecessary(codeTypeDeclaration);

            CodeTypeReferenceExpression codeTypeReferenceExpression = new CodeTypeReferenceExpression(codeTypeDeclaration.Name);

            //private static System.Resources.ResourceManager manager;
            CodeMemberField fieldManager = new CodeMemberField("System.Resources.ResourceManager", "manager");
            CodeFieldReferenceExpression fieldManagerExpression = new CodeFieldReferenceExpression(codeTypeReferenceExpression, fieldManager.Name);

            fieldManager.Attributes = MemberAttributes.Static | MemberAttributes.Private;
            codeTypeDeclaration.Members.Add(fieldManager);

            /*
                    [private|internal] static System.Resources.ResourceManager ResourceManager
                    {
                    get
                    {
                        if(manager == null)
                        {
                            manager = new System.Resources.ResourceManager( "Resources", typeof( Resources ).Assembly );
                        }

                        return manager;
                    }
                }
            */

            CodeBinaryOperatorExpression getResourceManagerExpressionIfNull = new CodeBinaryOperatorExpression(fieldManagerExpression, CodeBinaryOperatorType.IdentityEquality, new CodePrimitiveExpression(null));
            CodeObjectCreateExpression getResourceManagerExpressionNewManager = new CodeObjectCreateExpression(
                "System.Resources.ResourceManager",
                new CodePrimitiveExpression(resourceName),
                new CodePropertyReferenceExpression(new CodeTypeOfExpression(codeTypeReferenceExpression.Type), "Assembly")
                );
            CodeAssignStatement getResourceManagerExpressionInitializeManager = new CodeAssignStatement(fieldManagerExpression, getResourceManagerExpressionNewManager);

            CodeStatementCollection getResourceManagerExpression = new CodeStatementCollection();

            getResourceManagerExpression.AddRange(new CodeStatement[] {
                new CodeConditionStatement( getResourceManagerExpressionIfNull, getResourceManagerExpressionInitializeManager ),
                new CodeMethodReturnStatement( fieldManagerExpression )
                }
            );

            CodeMemberProperty propertyResourceManager = new CodeMemberProperty();
            propertyResourceManager.Name = "ResourceManager";
            propertyResourceManager.Type = new CodeTypeReference("System.Resources.ResourceManager");
            propertyResourceManager.Attributes = MemberAttributes.Public | MemberAttributes.Static;
            MakeInternalIfNecessary(propertyResourceManager);
            propertyResourceManager.GetStatements.AddRange(getResourceManagerExpression);
            codeTypeDeclaration.Members.Add(propertyResourceManager);

            for (int i = 0; i < resourceTypesUsed.Length; i++)
            {
                ArrayList list = resourceTypesUsed[i];

                if (list != null)
                {
                    Entry.ResourceTypeDescription typeDescription = Entry.ResourceTypeDescriptionFromResourceType((byte)i);

                    for (int iClassName = 0; iClassName < list.Count; iClassName++)
                    {
                        CreateHelperMethod(codeTypeDeclaration, typeDescription, (string)list[iClassName]);
                    }
                }
            }

            errors = new string[0];
            return ccu;
        }
        /// <summary>
        /// If no strongly typed resource class filename was specified, we come up with a default based on the
        /// input file name and the default language extension. Broken out here so it can be called from GenerateResource class.
        /// </summary>
        /// <param name="provider">A CodeDomProvider for the language</param>
        /// <param name="outputResourcesFile">Name of the output resources file</param>
        /// <returns>Filename for strongly typed resource class</returns>
        public static string GenerateDefaultStronglyTypedFilename(CodeDomProvider provider, string outputResourcesFile)
        {
            return Path.ChangeExtension(outputResourcesFile, provider.FileExtension);
        }

        /// <summary>
        /// Read resources from an XML or binary format file
        /// </summary>
        /// <param name="reader">Appropriate IResourceReader</param>
        /// <param name="fileName">Filename, for error messages</param>
        private void ReadResources(IResourceReader reader, String fileName)
        {
            using (reader)
            {
#if NETFRAMEWORK
                ResXResourceReader resXReader = reader as ResXResourceReader;

                if (resXReader != null)
                {
                    // get data nodes instead of the deserialized values so linked files can be read as raw bytes
                    // regardless of the type that the resource editor declared for them
                    resXReader.UseResXDataNodes = true;
                }
#endif

                IDictionaryEnumerator resEnum = reader.GetEnumerator();
                while (resEnum.MoveNext())
                {
                    string originalName = (string)resEnum.Key;
                    string name = SanitizeResourceName(originalName);
                    object value;
                    try
                    {
                        value = resEnum.Value;
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(null, null, null, fileName, 0, 0, 0, 0, "Cannot load resource '{0}': {1}", originalName, ex.Message);
                        continue;
                    }

#if NETFRAMEWORK
                    if (value is ResXDataNode dataNode)
                    {
                        // failures reading linked files are errors, let them reach ProcessFile
                        value = GetDataNodeValue(dataNode, resXReader?.BasePath, fileName);
                    }
#endif

                    AddResource(name, value, fileName, originalName);
                }
            }

            EnsureResourcesIds(resources);
        }

        /// <summary>
        /// Makes a resource name usable as an identifier in the strongly typed resource class.
        /// An optional ";id" suffix is preserved.
        /// </summary>
        internal static string SanitizeResourceName(string name)
        {
            int idSeparator = name.IndexOf(';');
            string baseName = idSeparator >= 0 ? name.Substring(0, idSeparator) : name;
            string idSuffix = idSeparator >= 0 ? name.Substring(idSeparator) : string.Empty;

            // Replace dots (and any other character that isn't valid in an identifier) with underscore.
            // 1. First reason  - this is what desktop resource generator does.
            // 2. Second reason - Extra dots causes resource generator to create name space and enumerations.
            //    This complicates the syntax and finally create invalid code if 2 or more dots are present.
            //    So we just make longer name.
            // 3. Third reason  - newer VS resource editors keep names as typed (e.g. with '-' or spaces).
            StringBuilder sanitizedName = new StringBuilder(baseName.Length + 1);

            foreach (char c in baseName)
            {
                sanitizedName.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            }

            if (sanitizedName.Length > 0 && char.IsDigit(sanitizedName[0]))
            {
                sanitizedName.Insert(0, '_');
            }

            return sanitizedName.ToString() + idSuffix;
        }

#if NETFRAMEWORK
        /// <summary>
        /// Gets the value of a resx data node.
        /// Linked files that aren't text are read as raw bytes, ignoring the type declared in the resx.
        /// Depending on the VS version, the resource editor declares images as System.Drawing.Bitmap or as System.Byte[].
        /// </summary>
        private object GetDataNodeValue(ResXDataNode dataNode, string basePath, string fileName)
        {
            ResXFileRef fileRef = dataNode.FileRef;

            if (fileRef != null
                && !fileRef.TypeName.StartsWith(typeof(string).FullName + ",", StringComparison.Ordinal)
                && fileRef.TypeName != typeof(string).FullName)
            {
                string linkedFilePath = fileRef.FileName;

                if (!Path.IsPathRooted(linkedFilePath))
                {
                    linkedFilePath = Path.Combine(basePath ?? Path.GetDirectoryName(Path.GetFullPath(fileName)), linkedFilePath);
                }

                return File.ReadAllBytes(linkedFilePath);
            }

            return assemblyList != null
                ? dataNode.GetValue(assemblyList)
                : dataNode.GetValue((System.ComponentModel.Design.ITypeResolutionService)null);
        }
#endif

        private static short GenerateIdFromResourceName(string s)
        {
            //adapted from BCL implementation

            int hash1 = (5381 << 16) + 5381;
            int hash2 = hash1;

            char[] chars = s.ToCharArray();

            int len = s.Length;

            for (int i = 0; i < len; i++)
            {
                char c = s[i];
                if (i % 2 == 0)
                {
                    hash1 = ((hash1 << 5) + hash1) ^ c;
                }
                else
                {
                    hash2 = ((hash2 << 5) + hash2) ^ c;
                }
            }

            int hash = hash1 + (hash2 * 1566083941);

            short ret = (short)((short)(hash >> 16) ^ (short)hash);

            return ret;
        }

        internal static void EnsureResourcesIds(ArrayList resources)
        {
            int iResource;
            Hashtable table = new Hashtable();

            if (resources.Count > UInt16.MaxValue)
            {
                throw new ApplicationException("Too many resources.  Maximum number of resources per ResourceSet is 65535");
            }

            for (iResource = 0; iResource < resources.Count; iResource++)
            {
                Entry entry = (Entry)resources[iResource];

                short id = entry.Id;

                if (table.ContainsKey(id))
                {
                    //rwolff -- check regarding boxed objects....

                    //duplicate id detected.
                    Entry entryDup = (Entry)table[id];

                    throw new ApplicationException(string.Format("Duplicate id detected.  Resources '{0}' and '{1}' are generating the same id=0x{2}", entry.Name, entryDup.Name, id));
                }

                table[id] = entry;
            }

            resources.Sort();
        }

        /// <summary>
        /// Read resources from a text format file
        /// </summary>
        /// <param name="fileName">Input resources filename</param>
        private void ReadTextResources(String fileName)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Write resources to an XML or binary format resources file.
        /// </summary>
        /// <remarks>Closes writer automatically</remarks>
        /// <param name="writer">Appropriate IResourceWriter</param>
        private void WriteResources(IResourceWriter writer)
        {
            try
            {
                foreach (Entry entry in resources)
                {
                    string key = entry.RawName;
                    object value = entry.Value;

                    if (writer is NanoResourceWriter)
                    {
                        ((NanoResourceWriter)writer).AddResource(entry);
                    }
                    else
                    {
                        writer.AddResource(key, value);
                    }
                }

                writer.Generate();
            }
            finally
            {
                writer.Close();
            }
        }

        /// <summary>
        /// Write resources to a text format resources file
        /// </summary>
        /// <param name="fileName">Output resources file</param>
        private void WriteTextResources(String fileName)
        {
            using (StreamWriter writer = new StreamWriter(fileName, false, Encoding.UTF8))
            {
                foreach (Entry entry in resources)
                {
                    String key = entry.Name;
                    Object v = entry.Value;
                    String value = v as String;
                    if (value == null)
                    {
                        logger.LogError(null, fileName, 0, 0, 0, 0, "GenerateResource.OnlyStringsSupported", key, v.GetType().FullName);
                    }
                    else
                    {
                        // Escape any special characters in the String.
                        value = value.Replace("\\", "\\\\");
                        value = value.Replace("\n", "\\n");
                        value = value.Replace("\r", "\\r");
                        value = value.Replace("\t", "\\t");

                        writer.WriteLine("{0}={1}", key, value);
                    }
                }
            }
        }

        /// <summary>
        /// Add a resource from a text file to the internal data structures
        /// </summary>
        /// <param name="name">Resource name</param>
        /// <param name="value">Resource value</param>
        /// <param name="inputFileName">Input file for messages</param>
        /// <param name="lineNumber">Line number for messages</param>
        /// <param name="linePosition">Column number for messages</param>
        /// <param name="originalName">Resource name before sanitization, for messages</param>
        private void AddResource(string name, object value, String inputFileName, int lineNumber, int linePosition, string originalName = null)
        {
            if (resourcesHashTable.ContainsKey(name))
            {
                if (originalName != null && originalName != name)
                {
                    logger?.LogWarning(null, null, null, inputFileName, lineNumber, linePosition, 0, 0, "Duplicate resource name '{0}' (originally '{1}'). Resource ignored.", name, originalName);
                }
                else
                {
                    logger?.LogWarning(null, null, null, inputFileName, lineNumber, linePosition, 0, 0, "Duplicate resource name '{0}'. Resource ignored.", name);
                }
                return;
            }

            if (value == null)
            {
                // ResXResourceReader returns a null value when a resource cannot be materialized
                // (e.g. a 'bytearray.base64' mimetype with no declared 'type' attribute). Skip it
                // with a clear warning instead of failing the whole build with an opaque NRE.
                logger?.LogWarning($"Resource '{name}' in '{inputFileName}' could not be loaded (value is null; missing or unsupported type/mimetype) and was skipped.");
                return;
            }

            Entry entry = Entry.CreateEntry(name, value, StronglyTypedNamespace, GenerateNestedEnums ? StronglyTypedClassName : string.Empty);

            Debug.Assert(entry.ClassName.Length > 0);

            resources.Add(entry);
            resourcesHashTable[name] = entry;
        }

        private void AddResource(string name, object value, String inputFileName, string originalName = null)
        {
            AddResource(name, value, inputFileName, 0, 0, originalName);
        }

        /// <summary>
        /// Name value resource pair to go in resources list
        /// </summary>
        internal abstract class Entry : IComparable
        {
            public class ResourceTypeDescription
            {
                public byte resourceType;
                public string helperName;
                public string runtimeType;
                public string defaultEnum;

                public ResourceTypeDescription(byte resourceType, string helperName, string runtimeType, string defaultEnum)
                {
                    this.resourceType = resourceType;
                    this.helperName = helperName;
                    this.runtimeType = runtimeType;
                    this.defaultEnum = defaultEnum;
                }
            }

            private static ResourceTypeDescription[] typeDescriptions = new ResourceTypeDescription[]
                {
                    null, //RESOURCE_Invalid
                    new ResourceTypeDescription(NanoResourceFile.ResourceHeader.RESOURCE_Bitmap, "GetBitmap", "nanoFramework.UI.Bitmap", "BitmapResources"),
                    new ResourceTypeDescription(NanoResourceFile.ResourceHeader.RESOURCE_Font, "GetFont", "nanoFramework.UI.Font", "FontResources"),
                    new ResourceTypeDescription(NanoResourceFile.ResourceHeader.RESOURCE_String, "GetString", "System.String", "StringResources"),
                    new ResourceTypeDescription(NanoResourceFile.ResourceHeader.RESOURCE_Binary, "GetBytes", "System.Byte[]", "BinaryResources"),
                    };

            public static ResourceTypeDescription ResourceTypeDescriptionFromResourceType(byte type)
            {
                if (type < NanoResourceFile.ResourceHeader.RESOURCE_Bitmap || type > NanoResourceFile.ResourceHeader.RESOURCE_Binary)
                {
                    throw new ArgumentException();
                }

                return typeDescriptions[type];
            }

            public static Entry CreateEntry(string name, object value, string defaultNamespace, string defaultDeclaringClass)
            {

                Entry entry = null;

                switch (value.GetType().Name)
                {
                    case "String":
                        entry = new StringEntry(name, value as string);
                        break;

                    case "Byte[]":
                        entry = CreateEntryFromBytes(name, value as byte[]);
                        break;

#if NETFRAMEWORK
                    case "Bitmap":
                        // images embedded in the resx (not linked files) that were deserialized as System.Drawing.Bitmap
                        using (MemoryStream bitmapStream = new MemoryStream())
                        {
                            Bitmap bitmapValue = (Bitmap)value;
                            ImageFormat bitmapFormat = bitmapValue.RawFormat.Equals(ImageFormat.MemoryBmp) ? ImageFormat.Bmp : bitmapValue.RawFormat;
                            bitmapValue.Save(bitmapStream, bitmapFormat);
                            entry = CreateEntryFromBytes(name, bitmapStream.ToArray());
                        }
                        break;

                    case "Icon":
                        // icons embedded in the resx (not linked files) that were deserialized as System.Drawing.Icon
                        using (MemoryStream iconStream = new MemoryStream())
                        {
                            ((Icon)value).Save(iconStream);
                            entry = CreateEntryFromBytes(name, iconStream.ToArray());
                        }
                        break;
#endif

                    case "MemoryStream":
                        // Examples  - .wav
                        // this is a binary resource
                        MemoryStream msOther = (MemoryStream)value;
                        byte[] memoryData = msOther.ToArray();
                        entry = new BinaryEntry(name, memoryData);
                        break;
                    default:
                        break;
                }

                if (entry == null)
                {
                    throw new Exception($"Resource '{name}' has unsupported type '{value.GetType().FullName}'. Supported: strings, byte[] and linked files.");
                }

                if (entry.Namespace.Length == 0)
                {
                    entry.Namespace = defaultNamespace;
                }

                if (entry.ClassName.Length == 0)
                {
                    ResourceTypeDescription typeDescription = ResourceTypeDescriptionFromResourceType(entry.ResourceType);
                    entry.ClassName = typeDescription.defaultEnum;

                    if (!string.IsNullOrEmpty(defaultDeclaringClass))
                    {
                        entry.ClassName = $"{defaultDeclaringClass}+{entry.ClassName}";
                    }
                }

                return entry;
            }

            private static Entry CreateEntryFromBytes(string name, byte[] rawValue)
            {
                if (rawValue == null)
                {
                    return null;
                }

                // read raw content so it can be saved as a binary entry resource (byte[])
                if (CrossPlatformBitmap.IsSupportedBitmap(rawValue))
                {
                    return new BitmapEntry(name, rawValue);
                }

                // This code handles fonts which have a resource header starting with a Magic Number
                // followed by a number of resources, e.g. each font letter etc...
                // If just a byte array, create a Binary Resource
                return (Entry)NanoResourcesEntry.TryCreateNanoResourcesEntry(name, rawValue)
                    ?? new BinaryEntry(name, rawValue);
            }

            private bool ParseId(string val, out short id)
            {
                val = val.Trim();
                bool fSuccess = false;

                if (val.StartsWith("0x", true, CultureInfo.InvariantCulture))
                {
                    ushort us;

                    fSuccess = ushort.TryParse(val.Substring(2), NumberStyles.AllowHexSpecifier, null, out us);

                    id = (short)us;
                }
                else
                {
                    fSuccess = short.TryParse(val, out id);
                }

                return fSuccess;
            }

            public Entry(string name, object value)
            {
                Value = value;
                Namespace = string.Empty;
                ClassName = string.Empty;
                field = string.Empty;
                rawName = name;

                //parse name

                string[] tokens = name.Split(';');
                string idValue;
                short idT;

                switch (tokens.Length)
                {
                    case 1:
                        name = tokens[0];
                        idValue = string.Empty;
                        break;
                    case 2:
                        name = tokens[0];
                        idValue = tokens[1];
                        break;
                    default:
                        throw new ArgumentException();
                }

                idValue = idValue.Trim();

                if (idValue.Length > 0)
                {
                    if (!ParseId(idValue, out idT))
                    {
                        throw new ApplicationException(string.Format("Cannot parse id '{0}' from resource '{1}'", idValue, name));
                    }

                    Id = idT;
                }
                else
                {
                    Id = GenerateIdFromResourceName(name);
                }

                int iDotLast = name.LastIndexOf('.');

                field = name;

                if (iDotLast >= 0)
                {
                    field = name.Substring(iDotLast + 1);

                    name = name.Substring(0, iDotLast);

                    iDotLast = name.LastIndexOf('.');
                    //iDotLast = name.LastIndexOfAny( new char[] { '.', '+' } );

                    ClassName = name.Trim();

                    if (iDotLast >= 0)
                    {
                        ClassName = name.Substring(iDotLast + 1).Trim();
                        Namespace = name.Substring(0, iDotLast).Trim();
                    }
                }
            }

            private string field;
            private string rawName;

            public string Name
            {
                get { return string.Format("{0}.{1}.{2};0x{3}", Namespace, ClassName, this.field, Id.ToString("X4")); }
            }

            public string RawName
            {
                get { return rawName; }
            }

            public object Value { get; }

            public short Id { get; set; }

            public string Namespace { get; set; }

            public string ClassName { get; set; }

            public string Field
            {
                get { return this.field; }
                set { this.field = value; }
            }

            #region IComparable Members

            int IComparable.CompareTo(object obj)
            {
                Entry entry = obj as Entry;

                if (entry == null)
                {
                    return -1;
                }

                return Id.CompareTo(entry.Id);
            }

            #endregion

            public virtual byte ResourceType
            {
                get
                {
                    if (Value.GetType() == typeof(string)) return NanoResourceFile.ResourceHeader.RESOURCE_String;

                    return NanoResourceFile.ResourceHeader.RESOURCE_Invalid;
                }
            }

            public virtual byte[] GenerateResourceData()
            {
                return null;
            }
        }

        private class StringEntry : Entry
        {
            public StringEntry(string name, string value) : base(name, value)
            {
            }

            private string StringValue
            {
                get { return Value as string; }
            }

            public override byte ResourceType
            {
                get
                {
                    return NanoResourceFile.ResourceHeader.RESOURCE_String;
                }
            }

            public override byte[] GenerateResourceData()
            {
                string val = StringValue + '\0';

                byte[] data = Encoding.UTF8.GetBytes(val);

                return data;
            }
        }

        private class BitmapEntry : Entry
        {
            private byte[] RawValue
            {
                get { return Value as byte[]; }
            }

            public BitmapEntry(string name, byte[] value) : base(name, value)
            {
            }

            public override byte ResourceType
            {
                get
                {
                    return NanoResourceFile.ResourceHeader.RESOURCE_Bitmap;
                }
            }

            public override byte[] GenerateResourceData()
            {
                return CrossPlatformBitmap.GenerateBitmapResourceData(RawValue);
            }
        }

        private class NanoResourcesEntry : Entry
        {
            NanoResourceFile.ResourceHeader resource;

            public NanoResourcesEntry(string name, byte[] value) : base(name, value)
            {
            }

            public static NanoResourcesEntry TryCreateNanoResourcesEntry(string name, byte[] value)
            {
                NanoResourcesEntry entry = null;

                try
                {
                    MemoryStream stream = new MemoryStream(value);

                    BinaryReader reader = new BinaryReader(stream);
                    uint magicNumber = reader.ReadUInt32();

                    stream.Position = 0;

                    if (magicNumber == NanoResourceFile.Header.MAGIC_NUMBER)
                    {
                        NanoResourceFile file = new NanoResourceFile();

                        file.Deserialize(reader);

                        if (file.resources.Length == 1)
                        {
                            NanoResourceFile.Resource resource = file.resources[0];

                            entry = new NanoResourcesEntry(name, resource.data);
                            entry.resource = resource.header;
                        }
                    }
                }
                catch
                {
                }

                return entry;
            }

            private byte[] RawValue
            {
                get { return Value as byte[]; }
            }

            public override byte ResourceType
            {
                get
                {
                    return resource.kind;
                }
            }

            public override byte[] GenerateResourceData()
            {
                return RawValue;
            }

        }

        private class BinaryEntry : Entry
        {
            public BinaryEntry(string name, byte[] value) : base(name, value)
            {

            }

            private byte[] BinaryValue
            {
                get { return Value as byte[]; }
            }

            public override byte ResourceType
            {
                get
                {
                    return NanoResourceFile.ResourceHeader.RESOURCE_Binary;
                }
            }

            public override byte[] GenerateResourceData()
            {
                return BinaryValue;
            }
        }

        #endregion // Code from ResGen.EXE

        internal class NanoResourceFile
        {
            /*
                    .nanoresources file format.  The Header is shared with the Metadataprocessor.  Everything else
                    is shared with the nanoCLR>

                    -------
                    Header
                    -------

                    uint MagicNumber = 0xf995b0a8;
                    uint Version;
                    uint SizeOfHeader;
                    uint SizeOfResourceHeader;          //size of all CLR_RECORD_RESOURCE structures to follow
                    uint NumberOfResources;             //number of resources

                    ---------------------
                    Resource Headers
                    ---------------------

                    Starting at Header.SizeOfHeader in the stream,
                    Header.NumberOfResources resourceHeader structures



            */

            public Header header;
            public Resource[] resources;

            public class Resource
            {
                public ResourceHeader header;
                public byte[] data;

                public Resource(ResourceHeader header, byte[] data)
                {
                    this.header = header;
                    this.data = data;
                }
            }

            public NanoResourceFile()
            {
                resources = new Resource[0];
            }

            public NanoResourceFile(Header header) : this()
            {
                this.header = header;
            }

            public void AddResource(Resource resource)
            {
                int cResource = resources.Length;

                Resource[] resourcesNew = new Resource[cResource + 1];
                resources.CopyTo(resourcesNew, 0);
                resourcesNew[cResource] = resource;
                resources = resourcesNew;
            }

            public void Serialize(BinaryWriter writer)
            {
                header.Serialize(writer);

                for (int iResource = 0; iResource < resources.Length; iResource++)
                {
                    Resource resource = resources[iResource];

                    resource.header.Serialize(writer);
                }

                for (int iResource = 0; iResource < resources.Length; iResource++)
                {
                    Resource resource = resources[iResource];

                    writer.Write(resource.data);
                }
            }

            public void Deserialize(BinaryReader reader)
            {
                header = new Header();
                header.Deserialize(reader);

                if (header.NumberOfResources == 0)
                {
                    throw new SerializationException("No resources found");
                }

                resources = new Resource[header.NumberOfResources];

                for (int iResource = 0; iResource < resources.Length; iResource++)
                {
                    Resource resource = new Resource(new ResourceHeader(), new byte[0]);

                    resources[iResource] = resource;
                    resource.header.Deserialize(reader);
                }

                reader.BaseStream.Position = header.OffsetOfResourceData;

                for (int iResource = 0; iResource < resources.Length; iResource++)
                {
                    Resource resource = resources[iResource];

                    resource.data = reader.ReadBytes((int)resource.header.size);
                }
            }

            #region Records

            public class Header
            {
                public const uint VERSION = 2;
                public const uint MAGIC_NUMBER = 0xf995b0a8;
                public const uint SIZE_FILE_HEADER = 5 * 4;
                public const uint SIZE_RESOURCE_HEADER = 2 * 4;

                public uint MagicNumber;
                public uint Version;
                public uint SizeOfHeader;
                public uint SizeOfResourceHeader;
                public uint NumberOfResources;

                public Header(uint numResources)
                {
                    MagicNumber = MAGIC_NUMBER;
                    Version = VERSION;
                    SizeOfHeader = SIZE_FILE_HEADER;
                    SizeOfResourceHeader = SIZE_RESOURCE_HEADER;
                    NumberOfResources = numResources;
                }

                public Header()
                {
                }

                public void Serialize(BinaryWriter writer)
                {
                    writer.Write(MagicNumber);
                    writer.Write(Version);
                    writer.Write(SizeOfHeader);
                    writer.Write(SizeOfResourceHeader);
                    writer.Write(NumberOfResources);
                }

                public void Deserialize(BinaryReader reader)
                {
                    MagicNumber = reader.ReadUInt32();
                    Version = reader.ReadUInt32();
                    SizeOfHeader = reader.ReadUInt32();
                    SizeOfResourceHeader = reader.ReadUInt32();
                    NumberOfResources = reader.ReadUInt32();

                    reader.BaseStream.Position = SizeOfHeader;

                    if (MagicNumber != MAGIC_NUMBER ||
                         SizeOfHeader < SIZE_FILE_HEADER ||
                         SizeOfResourceHeader < SIZE_RESOURCE_HEADER
                    )
                    {
                        throw new SerializationException();
                    }
                    else if (Version != VERSION)
                    {
                        throw new SerializationException(string.Format("Incompatible version (version {0}) found, expecting version {1}.", Version, VERSION));
                    }
                }

                public uint OffsetOfResourceData
                {
                    get
                    {
                        return SizeOfHeader + SizeOfResourceHeader * NumberOfResources;
                    }
                }
            }

            public class ResourceHeader
            {
                public const byte RESOURCE_Invalid = 0x00;
                public const byte RESOURCE_Bitmap = 0x01;
                public const byte RESOURCE_Font = 0x02;
                public const byte RESOURCE_String = 0x03;
                public const byte RESOURCE_Binary = 0x04;
                public const byte RESOURCE_Max = RESOURCE_Binary;

                public short id;
                public byte kind;
                public byte pad;
                public uint size;

                public ResourceHeader(short id, byte kind, uint size)
                {
                    this.id = id;
                    this.kind = kind;
                    pad = 0;
                    this.size = size;
                }

                public ResourceHeader()
                {
                }

                public void Serialize(BinaryWriter writer)
                {
                    writer.Write(id);
                    writer.Write(kind);
                    writer.Write(pad);
                    writer.Write(size);
                }

                public void Deserialize(BinaryReader reader)
                {
                    id = reader.ReadInt16();
                    kind = reader.ReadByte();
                    pad = reader.ReadByte();
                    size = reader.ReadUInt32();
                }
            }

            public class CLR_GFX_BitmapDescription
            {
                public const ushort c_ReadOnly = 0x0001;
                public const ushort c_Compressed = 0x0002;

                public const ushort c_Rotation0 = 0x0000;
                public const ushort c_Rotation90 = 0x0004;
                public const ushort c_Rotation180 = 0x0008;
                public const ushort c_Rotation270 = 0x000b;
                public const ushort c_RotationMask = 0x000b;

                public const byte c_CompressedRun = 0x80;
                public const byte c_CompressedRunSet = 0x40;
                public const byte c_CompressedRunLengthMask = 0x3f;
                public const byte c_UncompressedRunLength = 7;
                public const byte c_CompressedRunOffset = c_UncompressedRunLength + 1;

                // Note that these type definitions has to match the ones defined in
                // Bitmap.BitmapImageType enum defined in Graphics.cs
                public const byte c_TypeBitmap = 0;
                public const byte c_TypeGif = 1;
                public const byte c_TypeJpeg = 2;

                // !!!!WARNING!!!!
                // These fields should correspond to CLR_GFX_BitmapDescription in NanoCLR_Graphics.h
                // and should be 4-byte aligned in size. When these fields are changed, the version number
                // of the nanoresource file should be incremented, the nanofnts should be updated (buildhelper -convertfont ...)
                // and the MMP should also be updated as well. (Consult rwolff before touching this.)
                public uint m_width;
                public uint m_height;
                public ushort m_flags;
                public byte m_bitsPerPixel;
                public byte m_type;

                public CLR_GFX_BitmapDescription(ushort width, ushort height, ushort flags, byte bitsPerPixel, byte type)
                {
                    m_width = width;
                    m_height = height;
                    m_flags = flags;
                    m_bitsPerPixel = bitsPerPixel;
                    m_type = type;
                }

                public CLR_GFX_BitmapDescription()
                {
                }

                public void Serialize(BinaryWriter writer)
                {
                    writer.Write(m_width);
                    writer.Write(m_height);
                    writer.Write(m_flags);
                    writer.Write(m_bitsPerPixel);
                    writer.Write(m_type);
                }

                public void Deserialize(BinaryReader reader)
                {
                    m_width = reader.ReadUInt16();
                    m_height = reader.ReadUInt16();
                    m_flags = reader.ReadUInt16();
                    m_bitsPerPixel = reader.ReadByte();
                    m_type = reader.ReadByte();
                }
            }
            #endregion
        }

        internal class NanoResourceWriter : IResourceWriter
        {
            string fileName;
            ArrayList resources;

            public NanoResourceWriter(string fileName)
            {
                this.fileName = fileName;
                resources = new ArrayList();
            }

            public void AddResource(Entry entry)
            {
                resources.Add(entry);
            }

            private void Add(string name, object value)
            {
                Entry entry = Entry.CreateEntry(name, value, string.Empty, string.Empty);
                resources.Add(entry);
            }

            #region IResourceWriter Members

            void IResourceWriter.AddResource(string name, byte[] value)
            {
                Add(name, value);
            }

            void IResourceWriter.AddResource(string name, object value)
            {
                Add(name, value);
            }

            void IResourceWriter.AddResource(string name, string value)
            {
                Add(name, value);
            }

            void IResourceWriter.Close()
            {
                ((IDisposable)this).Dispose();
            }

            void IResourceWriter.Generate()
            {
                //PrepareToGenerate();
                ProcessResourceFiles.EnsureResourcesIds(resources);

                NanoResourceFile.Header header = new NanoResourceFile.Header((uint)resources.Count);
                NanoResourceFile file = new NanoResourceFile(header);

                for (int iResource = 0; iResource < resources.Count; iResource++)
                {
                    Entry entry = (Entry)resources[iResource];

                    byte[] data = entry.GenerateResourceData();
                    NanoResourceFile.ResourceHeader resource = new NanoResourceFile.ResourceHeader(entry.Id, entry.ResourceType, (uint)data.Length);

                    file.AddResource(new NanoResourceFile.Resource(resource, data));
                }

                using (FileStream fileStream = File.Open(fileName, FileMode.Create))
                {
                    BinaryWriter writer = new BinaryWriter(fileStream);
                    file.Serialize(writer);
                    fileStream.Flush();
                }
            }

            #endregion

            #region IDisposable Members

            void IDisposable.Dispose()
            {
            }

            #endregion
        }

        public class NanoResourceReader : IResourceReader
        {

            #region IResourceReader Members

            void IResourceReader.Close()
            {
                throw new NotImplementedException();
            }

            IDictionaryEnumerator IResourceReader.GetEnumerator()
            {
                throw new NotImplementedException();
            }

            #endregion

            #region IEnumerable Members

            IEnumerator IEnumerable.GetEnumerator()
            {
                throw new NotImplementedException();
            }

            #endregion

            #region IDisposable Members

            void IDisposable.Dispose()
            {
                throw new NotImplementedException();
            }

            #endregion
        }
    }

}
