using Dms.Core;

namespace Dms.Services;

public static class Labels
{
    public static string Of(TxStatus s) => s switch
    {
        TxStatus.New => "جديد", TxStatus.AwaitingReferral => "بانتظار الإحالة", TxStatus.Referred => "تمت الإحالة", TxStatus.AwaitingReceipt => "بانتظار الاستلام", TxStatus.InProgress => "قيد العمل",
        TxStatus.AwaitingInfo => "بانتظار معلومات إضافية", TxStatus.Answered => "تمت الإجابة", TxStatus.Returned => "أعيد إلى القسم المحيل", TxStatus.Completed => "مكتمل", _ => "مؤرشف"
    };

    public static string Of(RecipientStatus s) => s switch
    {
        RecipientStatus.Queued => "بانتظار الدور", RecipientStatus.Sent => "بانتظار الاستلام", RecipientStatus.Received => "مستلمة", RecipientStatus.InProgress => "قيد العمل", RecipientStatus.InfoRequested => "بانتظار معلومات",
        RecipientStatus.Completed => "منجزة", RecipientStatus.Returned => "معادة", RecipientStatus.Rejected => "مرفوضة", _ => "ملغاة"
    };

    public static string Of(Priority p) => p switch { Priority.Normal => "اعتيادي", Priority.High => "مهم", _ => "عاجل" };
}
