/// <summary>Подтверждение проверки кандидата SSH.</summary>
internal record SshCandidateCheckRequest(bool Confirm);
/// <summary>Запрос на смену имени клуба.</summary>
internal record ServerClubRequest(string Name, bool Confirm);
/// <summary>Параметры станции для пакетной регистрации.</summary>
internal record EnrollmentRow(string Machine, string Name, string Club = "");
/// <summary>Однократный ответ регистрации с раздельными учётными данными агента и службы.</summary>
internal record EnrollmentCreated(
    string Machine,
    string Name,
    string Club,
    string Id,
    string Token,
    string ServiceToken);
/// <summary>Подтверждаемая смена PIN клуба.</summary>
internal record ClubPinChange(string Pin, bool Confirm);
/// <summary>Идентификатор сотрудника для подтверждения приглашения.</summary>
internal record StaffInvitationConfirmation(long UserId, bool Confirm);
