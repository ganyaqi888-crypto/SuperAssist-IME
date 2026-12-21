import java.nio.file.*;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.qrcode.decoder.Decoder;

class QrCheck {
    public static void main(String[] args) throws Exception {
        var lines=Files.readAllLines(Path.of(args[0]));
        var matrix=new BitMatrix(49);
        for(int y=0;y<49;y++)
            for(int x=0;x<49;x++)
                if(lines.get(y+1).charAt(x)=='1') matrix.set(x,y);
        if(!new Decoder().decode(matrix).getText().equals(lines.get(0))) throw new AssertionError();
        System.out.println("Android ZXing decoder accepted compact v2 QR");
    }
}
