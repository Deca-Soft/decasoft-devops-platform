using Decasoft.DevOpsPlatform.Web.UI.Requests;

namespace Decasoft.DevOpsPlatform.ComponentTests;

// DOP-235: the fixed text of a finding whose version holds another value than the person's later message asks for.
[TestClass]
public sealed class SubmitCheckWordingTests : ComponentTest
{
    private const string LaterMessageDiffers = "later_message_differs";

    [TestMethod]
    public void ALaterMessageFindingNamesTheValueThisVersionHolds()
    {
        Assert.AreEqual("Your later message asks for a different value; this version has stsebstest01.", SubmitCheckWording.Finding(LaterMessageDiffers, "stsebstest01"));
        Assert.AreEqual("The requester's later message asks for a different value; this version has stsebstest01.", SubmitCheckWording.ForApprover(LaterMessageDiffers, "stsebstest01"));
    }

    [TestMethod]
    public void ALaterMessageFindingWithoutAValueUsesTheGenericForm()
    {
        Assert.AreEqual("Your later message asks for a different value than this version holds.", SubmitCheckWording.Finding(LaterMessageDiffers));
        Assert.AreEqual("The requester's later message asks for a different value than this version holds.", SubmitCheckWording.ForApprover(LaterMessageDiffers));
    }

    [TestMethod]
    public void AValueTheAssistantChoseStillReadsAsTheAssistants()
    {
        Assert.AreEqual("You didn't give this value: the assistant chose it.", SubmitCheckWording.Finding("parameter_not_from_requester", "stsebstest01"));
    }
}
