using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using LyraEuropa.Installer.Msi;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// msi.dll and the other native imports load from System32 only, never from a planted copy next to the program; the
/// same for the programs the setup host starts.
/// </summary>
public sealed class NativeSearchPathTests
{
    private const string AttributeName = nameof(DefaultDllImportSearchPathsAttribute);
    private const byte CallOpcode = 0x28;
    private const byte LoadStringOpcode = 0x72;

    [Fact]
    public void Every_msi_import_of_the_library_searches_System32_only()
    {
        MethodInfo[] imports = typeof(MsiNative)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
            .ToArray();

        imports.ShouldNotBeEmpty();
        DllImportSearchPath? assemblyPaths = typeof(MsiNative).Assembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>()?.Paths;
        foreach (MethodInfo import in imports)
        {
            (import.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>()?.Paths ?? assemblyPaths)
                .ShouldBe(DllImportSearchPath.System32, import.Name);
        }
    }

    [Fact]
    public void The_setup_host_imports_search_System32_only()
    {
        using PEReader pe = OpenHost();
        MetadataReader metadata = pe.GetMetadataReader();

        SearchPaths(metadata, metadata.GetAssemblyDefinition().GetCustomAttributes()).ShouldBe([(int)DllImportSearchPath.System32]);
        foreach (MethodDefinitionHandle handle in metadata.MethodDefinitions)
        {
            MethodDefinition method = metadata.GetMethodDefinition(handle);
            if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
            {
                SearchPaths(metadata, method.GetCustomAttributes())
                    .ShouldAllBe(paths => paths == (int)DllImportSearchPath.System32, metadata.GetString(method.Name));
            }
        }
    }

    [Fact]
    public void The_setup_host_restricts_every_later_library_load_to_System32_from_Main()
    {
        using PEReader pe = OpenHost();
        MetadataReader metadata = pe.GetMetadataReader();

        MethodDefinitionHandle import = metadata.MethodDefinitions.Single(handle =>
            metadata.GetString(metadata.GetMethodDefinition(handle).Name) == "SetDefaultDllDirectories");
        MethodDefinition importDefinition = metadata.GetMethodDefinition(import);
        importDefinition.Attributes.HasFlag(MethodAttributes.PinvokeImpl).ShouldBeTrue();
        metadata.GetString(metadata.GetModuleReference(importDefinition.GetImport().Module).Name).ShouldBe("kernel32.dll", StringCompareShould.IgnoreCase);

        MethodDefinitionHandle main = metadata.MethodDefinitions.Single(handle =>
            metadata.GetString(metadata.GetMethodDefinition(handle).Name) == "Main"
            && metadata.GetString(metadata.GetTypeDefinition(metadata.GetMethodDefinition(handle).GetDeclaringType()).Name) == "Program");
        Instructions(pe, metadata.GetMethodDefinition(main), CallOpcode).ShouldContain(MetadataTokens.GetToken(import));
    }

    [Fact]
    public void The_setup_host_names_Explorer_only_through_its_full_path()
    {
        using PEReader pe = OpenHost();
        MetadataReader metadata = pe.GetMetadataReader();

        // Every "explorer.exe" literal of the host (ldstr) lives in WindowsPrograms, which roots it in the Windows folder.
        UsersOf(pe, metadata, "explorer.exe").ShouldBe(["WindowsPrograms.get_Explorer"]);
    }

    [Fact]
    public void The_setup_host_asks_for_administrator_rights_for_its_private_copy_only()
    {
        using PEReader pe = OpenHost();

        // The verb that elevates is named once, for the copy that has no neighbour: never for the downloaded program.
        UsersOf(pe, pe.GetMetadataReader(), "runas").ShouldBe(["PrivateCopy.StartInfo"]);
    }

    /// <summary>The methods whose body loads the string <paramref name="literal"/>.</summary>
    private static string[] UsersOf(PEReader pe, MetadataReader metadata, string literal) =>
        metadata.MethodDefinitions
            .Select(metadata.GetMethodDefinition)
            .Where(method => Instructions(pe, method, LoadStringOpcode).Any(token =>
                metadata.GetUserString(MetadataTokens.UserStringHandle(token & 0x00FFFFFF)).Equals(literal, StringComparison.OrdinalIgnoreCase)))
            .Select(method => $"{metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name)}.{metadata.GetString(method.Name)}")
            .ToArray();

    private static PEReader OpenHost()
    {
        string host = typeof(NativeSearchPathTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "SetupHost").Value!;
        return new PEReader(File.OpenRead(host));
    }

    /// <summary>
    /// The 4-byte token operands of <paramref name="opcode"/> (call or ldstr) in the body of <paramref name="method"/>; a
    /// byte scan, kept only when the token's table byte matches the opcode (MethodDef/MemberRef or user string), so a
    /// stray operand byte cannot pass for an instruction.
    /// </summary>
    private static int[] Instructions(PEReader pe, MethodDefinition method, byte opcode)
    {
        if (method.RelativeVirtualAddress == 0)
        {
            return [];
        }

        byte[] il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
        var tokens = new List<int>();
        for (int index = 0; index + 4 < il.Length; index++)
        {
            int token = BitConverter.ToInt32(il, index + 1);
            byte table = (byte)(token >> 24);
            bool matches = opcode == LoadStringOpcode ? table == 0x70 : table is 0x06 or 0x0A;
            if (il[index] == opcode && matches)
            {
                tokens.Add(token);
            }
        }

        return tokens.ToArray();
    }

    /// <summary>The values of the search-path attributes in a list (blob: prolog 0x0001, then the int32 enum value).</summary>
    private static int[] SearchPaths(MetadataReader metadata, CustomAttributeHandleCollection attributes) =>
        attributes.Select(metadata.GetCustomAttribute)
            .Where(attribute => AttributeTypeName(metadata, attribute) == AttributeName)
            .Select(attribute =>
            {
                BlobReader blob = metadata.GetBlobReader(attribute.Value);
                blob.ReadUInt16();
                return blob.ReadInt32();
            })
            .ToArray();

    private static string? AttributeTypeName(MetadataReader metadata, CustomAttribute attribute) =>
        attribute.Constructor.Kind == HandleKind.MemberReference
        && metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is { Kind: HandleKind.TypeReference } parent
            ? metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name)
            : null;
}
