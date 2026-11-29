using DRN.Framework.SharedKernel.Domain;

#if DRN_FIXTURE_DirectPackage
namespace Consumer.Hosted.DirectPackage.QA;
#elif DRN_FIXTURE_TransitivePackage
namespace Consumer.Hosted.TransitivePackage.QA;
#elif DRN_FIXTURE_ExternalSource
namespace Consumer.Hosted.ExternalSource.QA;
#else
#error The convention probe must belong to a named consumer fixture.
#endif

#if DRN_CONVENTION_EXCEPTION
[System.Diagnostics.CodeAnalysis.SuppressMessage("DRN.Conventions.Architecture", "DRNARCHITECTURE004",
    Justification = "This exact fixture type intentionally tests distribution and narrow suppression in a Hosted project.")]
#endif
public sealed class ConventionProbe : Dto;
