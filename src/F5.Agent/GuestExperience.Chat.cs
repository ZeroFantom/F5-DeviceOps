using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using F5.Shared;

namespace F5.AgentInternal;

internal sealed partial class GuestExperience {
    // A reply belongs to one guest and one chat surface. Renewing a grant keeps both,
    // but logging out or replacing the chat invalidates pending replies.
    readonly record struct ChatTarget(int Epoch,ChatLog? View);
    ChatTarget CaptureChat()=>new(accountEpoch,history);
    bool SameChat(ChatTarget chat)=>chat.Epoch==accountEpoch&&chat.View!=null&&
        ReferenceEquals(chat.View,history)&&expanded&&ChatAvailable;
    void Reply(ChatTarget chat,string message){
        if(SameChat(chat)&&chat.View is {} view)view.Text+="\n\n"+message;
    }

    // Обработка вопроса и маршрутизация разрешённых намерений.
    async Task Ask(){if(!ChatAvailable||!expanded||question==null||history==null)return;var q=question.Text?.Trim();if(string.IsNullOrEmpty(q))return;
        var chat=CaptureChat();
        if(!AdminChatOpen&&GuestTimer.Parse(q) is {} timerCommand){question.Text="";history.Text+="\n\nВы: "+q;try{history.Text+="\n\nF5 · "+guestTimer.Handle(timerCommand);}catch{history.Text+="\n\nF5 · Не удалось выполнить команду таймера.";}if(history.Text.Length>8000)history.Text=history.Text[^8000..];return;}
        if(manualPaused||working||preparing||unloading||pendingAction!=null)return;
        question.Text="";history.Text=(history.Text+"\n\nВы: "+q);if(history.Text.Length>8000)history.Text=history.Text[^8000..];
        if(OfferNavigation(q))return;
        if(AdminChatOpen){
            if(GuestWindowExplorer.Offer(q) is {} explore){
                if(CanExecute(explore))Offer(explore);
                else Reply(chat,"F5 · "+NavigationHelp());
                return;
            }
            working=true;activityStage="Анализируем запрос";active=new();UpdateButtons();
            try{
                if(!model.Prepared)await model.Prepare(Set,active.Token);
                if(!SameChat(chat)||!AdminChatActive)return;
                Reply(chat,"F5 · AI · "+await model.Ask(q,knowledge,profile,Set,active.Token));
            }catch(OperationCanceledException){}
            catch{Reply(chat,"Локальная модель недоступна. Проверьте LM Studio и свободную память.");}
            finally{working=false;active.Dispose();active=null;UpdateButtons();}
            return;
        }
        if(q.StartsWith("Идея:",StringComparison.OrdinalIgnoreCase)||q.StartsWith("Предложение:",StringComparison.OrdinalIgnoreCase)){var idea=q[(q.IndexOf(':')+1)..].Trim();if(idea.Length is <5 or >1000){history.Text+="\n\nВведите идею (5–1000 символов). Не включайте личные данные.";return;}Offer(new("guest_idea",idea,"Передать текст идеи и номер ПК администраторам. Не включайте личные данные; сохранение до 90 дней"));return;}
        if(q.TrimEnd('?','!','.').Equals("Возможности AI",StringComparison.OrdinalIgnoreCase)){
            var policy=CurrentAvailability();
            var options=GuestMcp.AvailableDescriptions(policy).Concat(GuestPlanner.AvailableDescriptions(policy)).ToArray();
            history.Text+="\n\nF5 · AI: "+(options.Length==0?"Сейчас действия недоступны.":"Доступны для предложения (потребуется подтверждение):\n"+string.Join("\n",options.Select(x=>"• "+x)));
            return;
        }
        if(q.TrimEnd('?','!','.').Equals("Графы помощи",StringComparison.OrdinalIgnoreCase)){await ListSignedGraphs();return;}
        if(q.TrimEnd('?','!','.').Equals("Сценарии помощи",StringComparison.OrdinalIgnoreCase)){await ListSignedScenarios();return;}
        if(q.StartsWith("Граф:",StringComparison.OrdinalIgnoreCase)){var id=GuestScenarioClient.ParseGraphId(q);if(id==null){history.Text+="\n\nУкажите ID из списка «Графы помощи».";return;}await PrepareSignedGraph(id);return;}
        if(q.StartsWith("Сценарий:",StringComparison.OrdinalIgnoreCase)){var id=GuestScenarioClient.ParseId(q);if(id==null){history.Text+="\n\nУкажите ID из списка «Сценарии помощи».";return;}await PrepareSignedScenario(id);return;}
        if(GuestBonusCalculator.IsQuestion(q)&&!GuestPrompt.IsInternal(q)){
            var request=GuestBonusCalculator.Parse(q);
            if(request==null){history.Text+="\n\n"+GuestBonusCalculator.Help;return;}
            working=true;UpdateButtons();
            try{
                using var response=await send(HttpMethod.Post,"guest-bonus-estimate",request);
                var result=response.IsSuccessStatusCode?await response.Content.ReadFromJsonAsync<GuestBonusResult>():null;
                Reply(chat,"F5 · "+(result?.Message??"Не удалось подтвердить расчёт. Обратитесь к администратору."));
            }catch{Reply(chat,"Расчёт недоступен.");}
            finally{working=false;UpdateButtons();}
            return;
        }
        if(q.StartsWith("Игра:",StringComparison.OrdinalIgnoreCase)){var parts=q[5..].Split(';',StringSplitOptions.TrimEntries);var game=parts.Length==2?parts[0].ToLowerInvariant() switch{"cs2" or "кс2"=>"cs2","dota2" or "dota 2" or "дота 2" or "дота"=>"dota2","minecraft" or "майнкрафт"=>"minecraft",_=>""}:"";if(parts.Length!=2||!int.TryParse(parts[1],out var port)||!GuestLanGames.Valid(game,port)){history.Text+="\n\n"+GameHelp;return;}Offer(new("lan_open",game+";"+port,"Открыть приглашения в локальную игровую комнату этого ПК"));return;}
        if(q.StartsWith("Позови:",StringComparison.OrdinalIgnoreCase)){Offer(new("lan_invite",q[7..].Trim(),"Пригласить указанные ПК в свою игровую комнату"));return;}
        if(q.Equals("Приглашения",StringComparison.OrdinalIgnoreCase)){Offer(new("lan_list",null,"Показать входящие приглашения"));return;}
        if(q.Equals("Закрыть комнату",StringComparison.OrdinalIgnoreCase)){Offer(new("lan_close",null,"Закрыть игровую комнату"));return;}
        if(q.StartsWith("Принять:",StringComparison.OrdinalIgnoreCase)||q.StartsWith("Отклонить:",StringComparison.OrdinalIgnoreCase)){Offer(new(q.StartsWith("Принять:",StringComparison.OrdinalIgnoreCase)?"lan_accept":"lan_decline",q[(q.IndexOf(':')+1)..].Trim(),"Подтвердить решение по игровому приглашению"));return;}
        if(q.Contains("присоедин",StringComparison.OrdinalIgnoreCase)||q.Contains("играть вместе",StringComparison.OrdinalIgnoreCase)){history.Text+="\n\n"+GameHelp;return;}
        if(TicketCategory(q) is {} category){Offer(new("ticket_create",category,"Передать администратору номер ПК и категорию «"+GuestTicketCategories.Label(category)+"» (без переписки)"));return;}
        if(q.Trim().TrimEnd('?','.','!').Equals("Статус обращения",StringComparison.OrdinalIgnoreCase)){Offer(new("ticket_status",null,"Проверить статус обращения этого ПК"));return;}
        var intent=GuestMcp.Interpret(q);if(intent.Message!=null){history.Text+="\n\nF5 · AI: "+intent.Message;return;}if((intent.Action?.Name==GuestFaceitRepair.ActionName?intent.Action:GuestWindowExplorer.Offer(q)??intent.Action) is {} action){if(!CanExecute(action)){history.Text+="\n\nF5 · AI: "+GuestMcp.Denied;return;}Offer(action);return;}working=true;activityStage="Анализируем запрос";active=new();UpdateButtons();try{
        if(GuestGameLibrary.IsRecommendation(q)||GuestGameLibrary.WantsInventory(q)){
            var localGames=await GuestGameAvailability.Read();active.Token.ThrowIfCancellationRequested();
            if(SameChat(chat))history.Text+="\n\nF5 · "+(GuestGameLibrary.WantsInventory(q)?GuestGameLibrary.ListInstalled(localGames):GuestGameLibrary.Recommend(q,localGames).Text);
            return;
        }
        if(GuestGameLibrary.Answer(q) is {} gameHelp){history.Text+="\n\nF5 · "+gameHelp.Text;return;}
        if(poolEnabled){
            if(GuestPlanner.Topic(q) is {} localTopic){
                var proposal=GuestPlanner.Action(localTopic,q);
                if(proposal!=null&&CanExecute(proposal))Offer(proposal);
                else history.Text+="\n\nF5 · "+GuestMcp.Denied;
                return;
            }
            var answer=await AskPool(q,active.Token);
            active.Token.ThrowIfCancellationRequested();
            Reply(chat,"F5 · AI: "+answer);
            return;
        }
        if(GuestPlanner.Topic(q) is {} topic&&CurrentAvailability().CanOffer(topic)){
            GuestAction? planned=null;try{planned=await model.Plan(q,topic,profile,Set,active.Token);}catch(OperationCanceledException) when(active.IsCancellationRequested){throw;}catch{/* No model proposal: never invent an action. */}
            active.Token.ThrowIfCancellationRequested();
            if(!SameChat(chat))return;
            if(planned!=null&&CanExecute(planned)){Offer(planned);return;}
        }
        await RefreshKnowledge();active.Token.ThrowIfCancellationRequested();
        if(!SameChat(chat))return;
        var response=await model.Ask(q,knowledge,profile,Set,active.Token);
        active.Token.ThrowIfCancellationRequested();
        Reply(chat,"F5 · AI: "+response);
        }catch(OperationCanceledException){}
        catch{Reply(chat,"К сожалению, не удалось получить ответ. Пожалуйста, попробуйте позже или обратитесь к администратору.");}
        finally{working=false;active.Dispose();active=null;UpdateButtons();}}
}
