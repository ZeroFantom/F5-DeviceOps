using F5.Shared;
void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
bool Effective(string? club,string? configured,bool network,bool accounts,bool clubDefault,bool? stationOverride)=>GuestInternetPolicy.Effective(club,configured,network,accounts,clubDefault,stationOverride);
Require(!Effective("Arena","Arena",true,true,false,null),"Legacy default must be off");
Require(Effective("Arena","Arena",true,true,true,null),"Station inherits explicitly enabled club default");
Require(!Effective("Arena","Arena",true,true,true,false),"Explicit deny overrides enabled club default");
Require(Effective("Arena","Arena",true,true,false,true),"Explicit station opt-in");
Require(!Effective("Arena","Arena",false,true,true,true),"Disabled network tools must fail closed");
Require(!Effective("Arena","Arena",true,false,true,true),"Disabled accounts must fail closed");
Require(!Effective("Elsewhere","Arena",true,true,true,true),"Other club must fail closed");
Require(!Effective(null,"Arena",true,true,true,true),"Unknown club must fail closed");
Require(!Effective("Arena",null,true,true,true,true),"Unknown configured club must fail closed");
Console.WriteLine("PASS: default off, inheritance, explicit override, prerequisites, and club boundary");
