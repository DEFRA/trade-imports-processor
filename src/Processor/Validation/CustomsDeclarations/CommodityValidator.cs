using Defra.TradeImportsDataApi.Domain.CustomsDeclaration;
using Defra.TradeImportsProcessor.Processor.Extensions;
using FluentValidation;

namespace Defra.TradeImportsProcessor.Processor.Validation.CustomsDeclarations;

public class CommodityValidator : AbstractValidator<Commodity>
{
    public CommodityValidator(string correlationId, bool enableAlvsVal328Validation)
    {
        RuleFor(p => p.ItemNumber).NotNull().InclusiveBetween(1, 999).WithBtmsErrorCode("ERR016", correlationId);

        RuleFor(p => p.CustomsProcedureCode).NotEmpty().MaximumLength(7).WithBtmsErrorCode("ERR017", correlationId);

        RuleFor(p => p.TaricCommodityCode).NotEmpty().Matches("^\\d{10}$").WithBtmsErrorCode("ERR018", correlationId);

        RuleFor(p => p.GoodsDescription).NotEmpty().MaximumLength(280).WithBtmsErrorCode("ERR019", correlationId);

        RuleFor(p => p.ConsigneeId).NotEmpty().MaximumLength(18).WithBtmsErrorCode("ERR020", correlationId);

        RuleFor(p => p.ConsigneeName).NotEmpty().MaximumLength(35).WithBtmsErrorCode("ERR021", correlationId);

        RuleFor(p => p.NetMass).NotNull().WithBtmsErrorCode("ERR022", correlationId);

        RuleFor(p => p.ThirdQuantity)
            .HaveAValidDecimalFormat()
            .When(p => p.ThirdQuantity != null)
            .WithBtmsErrorCode("ERR023", correlationId);

        RuleFor(p => p.OriginCountryCode).NotNull().Length(2).WithBtmsErrorCode("ERR024", correlationId);

        RuleForEach(p => p.Documents)
            .SetValidator(item => new ImportDocumentValidator((int)item.ItemNumber!, correlationId));

        RuleForEach(p => p.Checks).SetValidator(item => new CheckValidator((int)item.ItemNumber!, correlationId));

        // CDMS-275 - NEW
        RuleFor(p => p.SupplementaryUnits)
            .HaveAValidDecimalFormat()
            .WithState(_ => "ALVSVAL108")
            .WithMessage(p =>
                $"Supplementary units format on item number {p.ItemNumber} is invalid. Your request with correlation ID {correlationId} has been terminated. Enter it in the format 99999999999.999."
            );

        // CDMS-254 - NEW
        RuleFor(p => p.NetMass)
            .HaveAValidDecimalFormat()
            .WithState(_ => "ALVSVAL109")
            .WithMessage(p =>
                $"Net mass format on item number {p.ItemNumber} is invalid. Your request with correlation ID {correlationId} has been terminated. Enter it in the format 99999999999.999."
            );

        // CDMS-249 / CDMS-699 - NEW
        RuleFor(p => p.Documents)
            .NotEmpty()
            .WithState(_ => "ALVSVAL318")
            .WithMessage(p =>
                $"Item {p.ItemNumber} has no document code. BTMS requires at least one item document. Your request with correlation ID {correlationId} has been terminated."
            )
            .When(IsNotAGmsNotification);

        // CDMS-265
        RuleForEach(p => p.Documents)
            .Must(MustHaveCorrectDocumentCodesForChecks)
            .WithMessage(
                (item, document) =>
                    $"Document code {document.DocumentCode} is not appropriate for the check code requested on ItemNumber {item.ItemNumber}. Your request with correlation ID {correlationId} has been terminated."
            )
            .WithState(_ => "ALVSVAL320")
            .When(p => p.Checks is not null);

        // CDMS-328 / CDMS-700
        RuleForEach(p => p.Checks)
            .Where(IsNotAGmsCheckCode)
            .Must(MustHaveDocumentForCheck)
            .WithMessage(
                (item, check) =>
                    $"Check code {check.CheckCode} on ItemNumber {item.ItemNumber} must have a document code. Your request with Correlation ID {correlationId} has been terminated."
            )
            .WithState(_ => "ALVSVAL321");

        // CDMS-327 / CDMS-698
        RuleFor(p => p.Checks)
            .Must(MustOnlyHaveOneCheckPerAuthority!)
            .WithMessage(p =>
                $"Item {p.ItemNumber} has more than one Item Check defined for the same authority. You can only provide one. Your service request with Correlation ID {correlationId} has been terminated."
            )
            .WithState(_ => "ALVSVAL317")
            .When(p => p.Checks is not null);

        if (enableAlvsVal328Validation)
        {
            // CDMS-267
            RuleFor(p => p.Checks)
                .Must(MustHavePoAoCheck!)
                .WithMessage(p =>
                    $"An IUU document has been specified for ItemNumber {p.ItemNumber}. Request a manual clearance if the item does not require a CHED P. Your request with correlation ID {correlationId} has been terminated."
                )
                .WithState(_ => "ALVSVAL328")
                .When(x => x.Checks is not null && x.Checks.Any(y => y.CheckCode == "H224"));
        }
    }

    private static bool IsNotAGmsCheckCode(CommodityCheck check)
    {
        return check.CheckCode != "H220";
    }

    private static bool IsNotAGmsNotification(Commodity commodity)
    {
        return commodity.Checks == null || commodity.Checks.All(IsNotAGmsCheckCode);
    }

    private static bool MustHaveCorrectDocumentCodesForChecks(Commodity commodity, ImportDocument importDocument)
    {
        var checkCodes = CustomsDeclarationMappings
            .AuthorityDocumentChecks.Where(x => x.DocumentCode == importDocument.DocumentCode)
            .Select(x => x.CheckCode);
        return commodity.Checks != null && commodity.Checks.Any(x => checkCodes.Contains(x.CheckCode));
    }

    private static bool MustHaveDocumentForCheck(Commodity commodity, CommodityCheck check)
    {
        var documentCodes = CustomsDeclarationMappings
            .AuthorityDocumentChecks.Where(x => x.CheckCode == check.CheckCode)
            .Select(x => x.DocumentCode);
        return commodity.Documents != null && commodity.Documents.Any(x => documentCodes.Contains(x.DocumentCode));
    }

    private static bool IsNotAnIuuCheckCode(string? checkCode)
    {
        return checkCode != "H224";
    }

    private static bool MustOnlyHaveOneCheckPerAuthority(Commodity commodity, CommodityCheck[] checks)
    {
        var checkCodes = checks.Select(x => x.CheckCode).Where(IsNotAnIuuCheckCode);

        var multipleCheckCodeMatches = CustomsDeclarationMappings
            .AuthorityDocumentChecks.Select(a => new { a.Name, a.CheckCode })
            .Distinct()
            .Select(a => new { a.Name, Count = checkCodes.Count(c => c == a.CheckCode) })
            .Where(a => a.Count > 1);

        return !multipleCheckCodeMatches.Any();
    }

    private static bool MustHavePoAoCheck(Commodity commodity, CommodityCheck[] checks)
    {
        return checks.Any(x => x.CheckCode == "H222");
    }
}
