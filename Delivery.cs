using System.Text.Json;
using MySqlConnector;
public record DeliveryInput(string Address,decimal Weight,decimal Length,decimal Width,decimal Height,decimal Distance);
public record Tariff(string Name,decimal MaxWeight,decimal Length,decimal Width,decimal Height,decimal BasePrice,decimal PerKm,decimal KmPerDay,int ExtraDays,decimal MinDistance,decimal MaxDistance);
public record DeliveryOption(string Name,bool Fits,string Reason,decimal Price,int Days);
public record DeliveryQuote(string Transport,decimal Price,int Days,List<DeliveryOption> Options);
public static class Delivery
{
    public const string Waiting="Ожидает передачи",Cancelled="Отменён",Delivered="Доставлен";
    // Статусы, которые можно выбрать вручную. Отмена выполняется отдельной кнопкой.
    public static readonly string[] Statuses={Waiting,"В пути","Задерживается",Delivered};

    static List<Tariff> Tariffs()=>JsonSerializer.Deserialize<List<Tariff>>(File.ReadAllText("delivery.json"),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;

    static void Validate(DeliveryInput d)
    {
        if(string.IsNullOrWhiteSpace(d.Address)||d.Address.Length>300)throw new ArgumentException("Указать адрес доставки (до 300 символов).");
        if(d.Weight<0.01m||d.Weight>60000)throw new ArgumentException("Вес груза: от 0,01 до 60000 кг.");
        if(new[]{d.Length,d.Width,d.Height}.Any(x=>x<0.01m||x>100))throw new ArgumentException("Габариты груза: от 0,01 до 100 м.");
        if(d.Distance<0.1m||d.Distance>10000)throw new ArgumentException("Дальность доставки: от 0,1 до 10000 км.");
    }

    // Перебирает виды транспорта и выбирает самый дешёвый из подходящих (при равной цене — самый быстрый).
    public static DeliveryQuote Calculate(DeliveryInput d)
    {
        Validate(d);
        var options=new List<DeliveryOption>();
        foreach(var t in Tariffs())
        {
            // Груз можно развернуть на полу (длина и ширина меняются местами), но не переворачивать.
            bool size=d.Height<=t.Height&&((d.Length<=t.Length&&d.Width<=t.Width)||(d.Width<=t.Length&&d.Length<=t.Width));
            string reason=d.Weight>t.MaxWeight?"превышен вес":!size?"не проходит по габаритам":d.Distance<t.MinDistance?$"только от {t.MinDistance} км":d.Distance>t.MaxDistance?$"только до {t.MaxDistance} км":"";
            decimal price=Math.Round(t.BasePrice+t.PerKm*d.Distance,2,MidpointRounding.AwayFromZero);
            int days=Math.Max(1,(int)Math.Ceiling(d.Distance/t.KmPerDay))+t.ExtraDays;
            options.Add(new(t.Name,reason=="",reason,price,days));
        }
        var best=options.Where(o=>o.Fits).OrderBy(o=>o.Price).ThenBy(o=>o.Days).FirstOrDefault()
            ??throw new ArgumentException("Нет подходящего транспорта: груз негабаритный или слишком тяжёлый. Нужен индивидуальный расчёт.");
        return new(best.Name,best.Price,best.Days,options);
    }

    // Заказ, строка заказа и доставка сохраняются одной транзакцией.
    public static int CreateOrder(MySqlConnection c,string customer,int actor,int product,int quantity,DeliveryInput d)
    {
        if(quantity<=0)throw new ArgumentException("Количество должно быть положительным.");
        var q=Calculate(d);
        using var tx=c.BeginTransaction();
        Database.Exec(c,"INSERT INTO orders(customer_id,created_by) VALUES(@c,@u)",("@c",customer),("@u",actor));
        int id=Convert.ToInt32(Database.Rows(c,"SELECT LAST_INSERT_ID() id")[0]["id"]);
        Database.Exec(c,"INSERT INTO order_lines(order_id,product_id,quantity) VALUES(@o,@p,@q)",("@o",id),("@p",product),("@q",quantity));
        Database.Exec(c,"INSERT INTO deliveries(order_id,address,weight_kg,length_m,width_m,height_m,distance_km,transport,price,days) VALUES(@o,@a,@w,@l,@wd,@h,@dist,@t,@price,@days)",
            ("@o",id),("@a",d.Address.Trim()),("@w",d.Weight),("@l",d.Length),("@wd",d.Width),("@h",d.Height),("@dist",d.Distance),("@t",q.Transport),("@price",q.Price),("@days",q.Days));
        tx.Commit();
        return id;
    }

    // Доставленную или отменённую доставку изменить нельзя.
    public static bool SetStatus(MySqlConnection c,int orderId,string status)
    {
        using var cmd=Database.Cmd(c,"UPDATE deliveries SET status=@s WHERE order_id=@id AND status NOT IN (@done,@cancelled)",("@s",status),("@id",orderId),("@done",Delivered),("@cancelled",Cancelled));
        return cmd.ExecuteNonQuery()>0;
    }
}
