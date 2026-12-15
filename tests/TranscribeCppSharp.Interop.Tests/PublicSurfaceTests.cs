using System.Reflection;
using Xunit;

namespace TranscribeCppSharp.Interop.Tests;

/// <summary>
/// Guards the client-facing surface: native pointers stay behind the documented
/// escape hatches instead of spreading into Model/Session/builders/results.
/// </summary>
public class PublicSurfaceTests
{
    private static readonly HashSet<string> AllowedIntPtrMembers =
    [
        "TranscribeCppSharp.BackendDevice.Handle",
        "TranscribeCppSharp.Backends.GetDeviceInfo",
        "TranscribeCppSharp.ModelLoadParamsBuilder.WithDevice",
        "TranscribeCppSharp.Model.CheckExt",
        "TranscribeCppSharp.AbiValidation.StructSize",
        "TranscribeCppSharp.AbiValidation.StructAlign",
    ];

    [Fact]
    public void PublicSurface_DoesNotLeakIntPtrOutsideDocumentedEscapeHatches()
    {
        Assembly wrapper = typeof(Model).Assembly;
        var found = new List<string>();

        foreach (Type type in wrapper.GetExportedTypes())
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            foreach (PropertyInfo property in type.GetProperties(flags))
            {
                if (IsPointerLike(property.PropertyType)
                    && (property.GetMethod?.IsPublic == true || property.SetMethod?.IsPublic == true))
                {
                    Remember($"{type.FullName}.{property.Name}");
                }
            }

            foreach (FieldInfo field in type.GetFields(flags))
            {
                if (IsPointerLike(field.FieldType))
                {
                    Remember($"{type.FullName}.{field.Name}");
                }
            }

            foreach (ConstructorInfo ctor in type.GetConstructors(flags))
            {
                if (ctor.GetParameters().Any(p => IsPointerLike(p.ParameterType)))
                {
                    Remember($"{type.FullName}..ctor");
                }
            }

            foreach (MethodInfo method in type.GetMethods(flags))
            {
                if (method.IsSpecialName)
                {
                    continue;
                }

                if (IsPointerLike(method.ReturnType)
                    || method.GetParameters().Any(p => IsPointerLike(p.ParameterType)))
                {
                    Remember($"{type.FullName}.{method.Name}");
                }
            }
        }

        Assert.True(found.Count == 0, $"Unexpected IntPtr in public surface: {string.Join(", ", found)}");

        void Remember(string name)
        {
            if (!AllowedIntPtrMembers.Contains(name))
            {
                found.Add(name);
            }
        }
    }

    private static bool IsPointerLike(Type type)
    {
        if (type == typeof(IntPtr) || type == typeof(UIntPtr))
        {
            return true;
        }

        if (type.IsByRef || type.IsArray)
        {
            return IsPointerLike(type.GetElementType()!);
        }

        return type.IsGenericType && type.GetGenericArguments().Any(IsPointerLike);
    }
}
