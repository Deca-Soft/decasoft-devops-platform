using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using global::Azure.ResourceManager.Resources.Deployments.Models;

namespace Decasoft.DevOpsPlatform.UnitTests.Azure;

[TestClass]
public sealed class PreviewMappingTests
{
    [TestMethod]
    public void EveryWhatIfChangeTypeHasAKind()
    {
        Assert.AreEqual(PredictedChangeKind.Create, ArmWhatIfPreviewService.Map(WhatIfChangeType.Create));
        Assert.AreEqual(PredictedChangeKind.Delete, ArmWhatIfPreviewService.Map(WhatIfChangeType.Delete));
        Assert.AreEqual(PredictedChangeKind.Deploy, ArmWhatIfPreviewService.Map(WhatIfChangeType.Deploy));
        Assert.AreEqual(PredictedChangeKind.Ignore, ArmWhatIfPreviewService.Map(WhatIfChangeType.Ignore));
        Assert.AreEqual(PredictedChangeKind.Modify, ArmWhatIfPreviewService.Map(WhatIfChangeType.Modify));
        Assert.AreEqual(PredictedChangeKind.NoChange, ArmWhatIfPreviewService.Map(WhatIfChangeType.NoChange));
        Assert.AreEqual(PredictedChangeKind.Unsupported, ArmWhatIfPreviewService.Map(WhatIfChangeType.Unsupported));
    }

    [TestMethod]
    public void AnUnknownChangeTypeIsNotMistakenForASafeOne()
    {
        Assert.AreEqual(PredictedChangeKind.Unknown, ArmWhatIfPreviewService.Map((WhatIfChangeType)999));
    }
}
